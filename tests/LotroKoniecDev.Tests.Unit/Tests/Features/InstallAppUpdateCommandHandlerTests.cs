using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.Tests.Unit.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class InstallAppUpdateCommandHandlerTests : IDisposable
{
    private const string InstallerName = "LotroPoPolsku-Setup-0.3.0.exe";

    private const string Hash = "aa0c3c6a3b0e6f3e9c1d2b7a8e5f4c3b2a1908f7e6d5c4b3a29180f7e6d5c4b3";

    private static readonly DesktopVersion Version = new(0, 3, 0);

    private static readonly Uri InstallerUri =
        new("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe");

    private static readonly Uri ChecksumUri =
        new("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256");

    private static readonly Uri SignatureUri =
        new("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256.sig");

    private static readonly string DownloadFolder = Path.Combine("updates", "abc");

    private static readonly string LogPath = Path.Combine("LotroPoPolsku", "update-install.log");

    private readonly IGitHubReleaseClient _releaseClient = Substitute.For<IGitHubReleaseClient>();
    private readonly IAppUpdateWorkspace _workspace = Substitute.For<IAppUpdateWorkspace>();
    private readonly IInstallerFileOpener _opener = Substitute.For<IInstallerFileOpener>();
    private readonly IOpenedInstaller _installer = Substitute.For<IOpenedInstaller>();
    private readonly IStartedInstaller _startedInstaller = Substitute.For<IStartedInstaller>();
    private readonly IProgress<OperationProgress> _progress = Substitute.For<IProgress<OperationProgress>>();
    private readonly ReleaseSignatureBuilder _signer = new();
    private readonly InstallAppUpdateCommandHandler _sut;

    [Fact]
    public async Task Handle_NullCommand_Throws()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => _sut.Handle(null!, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Handle_AMatchingInstaller_StartsItWithThePinnedArgumentsAndTheLogPath()
    {
        // Act
        Result result = await Install(Command());

        // Assert: the start is the whole point and returns nothing else to look at.
        result.IsSuccess.ShouldBeTrue();
        _installer.Received(1).Start(
            $"/SILENT /NOCANCEL /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS \"/LOG={LogPath}\"");
    }

    [Fact]
    public async Task Handle_AMatchingInstaller_DownloadsItIntoTheFreshFolderUnderItsReleaseName()
    {
        // Act
        await Install(Command());

        // Assert
        _opener.Received(1).Open(Path.Combine(DownloadFolder, InstallerName));
    }

    [Fact]
    public async Task Handle_TheHashInUpperCase_StillMatches()
    {
        // Arrange
        ReleaseHasChecksumFile($"{Hash.ToUpperInvariant()}  {InstallerName}\n");

        // Act
        Result result = await Install(Command());

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Handle_AHashMismatch_RefusesAndNeverStartsTheInstaller()
    {
        // Arrange
        _installer.Sha256Hex.Returns("bb" + Hash[2..]);

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.HashMismatchCode);
        _installer.DidNotReceive().Start(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_AnyEnding_ReleasesTheHeldInstaller()
    {
        // Arrange
        _installer.Sha256Hex.Returns("bb" + Hash[2..]);

        // Act
        await Install(Command());

        // Assert: the held handle has no other trace once the handler returns.
        _installer.Received(1).Dispose();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a checksum")]
    [InlineData(Hash + "  LotroPoPolsku-Setup-0.2.0.exe\n")]
    public async Task Handle_ABrokenChecksumFile_RefusesBeforeTheInstallerIsDownloaded(string content)
    {
        // Arrange: signed, so only the file's own content is wrong.
        ReleaseHasChecksumFile(content);

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.ChecksumFileInvalidCode);
        await _releaseClient.DidNotReceive().DownloadFileAsync(
            Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<IProgress<OperationProgress>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_TheChecksumFile_IsReadWithItsOneKibLimit()
    {
        // Act
        await Install(Command());

        // Assert
        await _releaseClient.Received(1).DownloadTextAsync(ChecksumUri, 1024, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_TheInstaller_IsDownloadedWithIts256MibLimitAndTheSharedProgress()
    {
        // Act
        await Install(Command());

        // Assert
        await _releaseClient.Received(1).DownloadFileAsync(
            InstallerUri, Path.Combine(DownloadFolder, InstallerName), 256L * 1024 * 1024, _progress, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("checksum")]
    [InlineData("signature")]
    [InlineData("installer")]
    [InlineData("log")]
    [InlineData("open")]
    public async Task Handle_AStepBeforeTheStartFails_ReturnsItsErrorAndStartsNothing(string step)
    {
        // Arrange
        Error error = new($"AppUpdate.Test.{step}", "failed");
        switch (step)
        {
            case "folder":
                _workspace.CreateDownloadFolder().Returns(Result.Failure<string>(error));
                break;
            case "checksum":
                _releaseClient.DownloadTextAsync(Arg.Any<Uri>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure<string>(error));
                break;
            case "signature":
                _releaseClient.DownloadTextAsync(SignatureUri, Arg.Any<long>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure<string>(error));
                break;
            case "installer":
                _releaseClient.DownloadFileAsync(
                        Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<IProgress<OperationProgress>>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure(error));
                break;
            case "log":
                _workspace.PrepareInstallerLogPathAsync(Arg.Any<CancellationToken>()).Returns(Result.Failure<string>(error));
                break;
            default:
                _opener.Open(Arg.Any<string>()).Returns(Result.Failure<IOpenedInstaller>(error));
                break;
        }

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.ShouldBe(error);
        _installer.DidNotReceive().Start(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_AHashMismatch_DeletesTheRefusedFileAfterReleasingIt()
    {
        // Arrange
        _installer.Sha256Hex.Returns("bb" + Hash[2..]);

        // Act
        await Install(Command());

        // Assert: Windows cannot delete a file that is still held, so the order matters.
        Received.InOrder(() =>
        {
            _installer.Dispose();
            _workspace.DeleteDownloadFolder(DownloadFolder);
        });
    }

    [Theory]
    [InlineData("checksum")]
    [InlineData("signature")]
    [InlineData("installer")]
    [InlineData("start")]
    public async Task Handle_AFailureAfterTheFolderWasMade_DeletesTheFolder(string step)
    {
        // Arrange
        Error error = new($"AppUpdate.Test.{step}", "failed");
        switch (step)
        {
            case "checksum":
                _releaseClient.DownloadTextAsync(Arg.Any<Uri>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure<string>(error));
                break;
            case "signature":
                _releaseClient.DownloadTextAsync(SignatureUri, Arg.Any<long>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure<string>(error));
                break;
            case "installer":
                _releaseClient.DownloadFileAsync(
                        Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<IProgress<OperationProgress>>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure(error));
                break;
            default:
                _installer.Start(Arg.Any<string>()).Returns(Result.Failure<IStartedInstaller>(error));
                break;
        }

        // Act
        await Install(Command());

        // Assert: the folder is a side effect the result does not show.
        _workspace.Received(1).DeleteDownloadFolder(DownloadFolder);
    }

    [Fact]
    public async Task Handle_AStartedInstaller_KeepsItsFolder()
    {
        // Act
        await Install(Command());

        // Assert: the installer runs from that folder.
        _workspace.DidNotReceive().DeleteDownloadFolder(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_NoFolderCouldBeMade_DeletesNothing()
    {
        // Arrange
        _workspace.CreateDownloadFolder()
            .Returns(Result.Failure<string>(DomainErrors.AppUpdate.FileSystemError("updates", "denied")));

        // Act
        await Install(Command());

        // Assert
        _workspace.DidNotReceive().DeleteDownloadFolder(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_TheInstallerDoesNotStart_ReturnsThatReason()
    {
        // Arrange
        _installer.Start(Arg.Any<string>()).Returns(Result.Failure<IStartedInstaller>(DomainErrors.AppUpdate.InstallerStartFailed("blocked")));

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.InstallerStartFailedCode);
    }

    [Fact]
    public async Task Handle_TheInstallerDoesNotStart_DeletesTheRecordItWrote()
    {
        // Arrange
        _installer.Start(Arg.Any<string>()).Returns(Result.Failure<IStartedInstaller>(DomainErrors.AppUpdate.InstallerStartFailed("blocked")));

        // Act
        await Install(Command());

        // Assert: a repair of the installed version would otherwise read as finished at the next start (spec 0016).
        Received.InOrder(() =>
        {
            _workspace.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.0");
            _workspace.DeleteUpdateRecord();
        });
    }

    [Fact]
    public async Task Handle_TheSignatureFile_IsReadFromThisVersionsReleaseWithItsFourKibLimit()
    {
        // Act
        await Install(Command());

        // Assert
        await _releaseClient.Received(1).DownloadTextAsync(SignatureUri, 4096, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ASignatureByAnotherKey_RefusesBeforeTheInstallerIsDownloaded()
    {
        // Arrange
        using ReleaseSignatureBuilder stranger = new();
        ReleaseHasSignature(stranger.Sign($"{Hash}  {InstallerName}\n"));

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        await _releaseClient.DidNotReceive().DownloadFileAsync(
            Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<IProgress<OperationProgress>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_AChecksumFileChangedAfterItWasSigned_IsRefusedAndNothingIsStarted()
    {
        // Arrange: the signature is the maintainer's, over the file as it was before someone swapped the hash.
        ReleaseHasSignature(_signer.Sign($"{"bb" + Hash[2..]}  {InstallerName}\n"));

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        _installer.DidNotReceive().Start(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_ASignatureMadeWithoutThePin_IsRefused()
    {
        // Arrange
        ReleaseHasSignature(_signer.Sign($"{Hash}  {InstallerName}\n", new SignatureParts { Flags = 0x01 }));

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
    }

    [Fact]
    public async Task Handle_ABrokenChecksumFileWithABadSignature_IsRefusedForTheSignature()
    {
        // Arrange: the signature is checked first, so an unsigned file is never parsed.
        _releaseClient.DownloadTextAsync(ChecksumUri, Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success("not a checksum"));

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
    }

    [Fact]
    public async Task Handle_ARefusedSignature_DeletesTheDownloadFolder()
    {
        // Arrange
        ReleaseHasSignature("not a signature");

        // Act
        await Install(Command());

        // Assert: the folder is the only trace the refusal could leave.
        _workspace.Received(1).DeleteDownloadFolder(DownloadFolder);
    }

    [Fact]
    public async Task Handle_ARefusedSignature_LogsAWarningWithTheExactCause()
    {
        // Arrange: the player sees one text for every cause, so the log is the only place that names it.
        ReleaseHasSignature(_signer.Sign($"{Hash}  {InstallerName}\n", new SignatureParts { Flags = 0x01 }));
        using CapturingLoggerFactory logs = new();
        InstallAppUpdateCommandHandler sut = new(
            _releaseClient,
            new ReleaseSignatureVerifier(_signer.SignersLine),
            _workspace,
            _opener,
            _progress,
            new InstallAppUpdateCommandValidator(),
            logs.CreateLogger<InstallAppUpdateCommandHandler>());

        // Act
        await sut.Handle(Command(), CancellationToken.None);

        // Assert
        CapturingLoggerFactory.LogEntry entry = logs.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.EventId.Id.ShouldBe(5308);
        entry.Message.ShouldContain("without the key's PIN");
    }

    [Fact]
    public async Task Handle_TheSignatureFileCannotBeDownloaded_ReturnsThatReasonAndDownloadsNoInstaller()
    {
        // Arrange
        _releaseClient.DownloadTextAsync(SignatureUri, Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<string>(DomainErrors.AppUpdate.UnexpectedStatus(404)));

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.UnexpectedStatusCode);
        await _releaseClient.DidNotReceive().DownloadFileAsync(
            Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<IProgress<OperationProgress>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_TheInstallerEndsWithAnErrorWhileTheAppRuns_IsInstallerFailedWithItsExitCode()
    {
        // Arrange: Setup closes the app before it copies, so an exit code reaches the app only when it stopped early.
        _startedInstaller.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(7);

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.ShouldBe(DomainErrors.AppUpdate.InstallerFailed(7));
    }

    [Fact]
    public async Task Handle_TheInstallerEndsWithAnError_DeletesTheFolderAndLogsAWarningWithTheExitCode()
    {
        // Arrange
        _startedInstaller.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(5);
        using CapturingLoggerFactory logs = new();
        InstallAppUpdateCommandHandler sut = CreateHandler(logs.CreateLogger<InstallAppUpdateCommandHandler>());

        // Act
        await sut.Handle(Command(), CancellationToken.None);

        // Assert: the folder and the log line are side effects the result does not show.
        _workspace.Received(1).DeleteDownloadFolder(DownloadFolder);
        CapturingLoggerFactory.LogEntry entry = logs.Entries.Where(logged => logged.Level >= LogLevel.Warning).ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.EventId.Id.ShouldBe(5309);
        entry.Message.ShouldContain("exit code 5");
    }

    [Fact]
    public async Task Handle_TheInstallerEndsWithAnErrorWhileTheAppRuns_DeletesTheRecord()
    {
        // Arrange
        _startedInstaller.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(7);

        // Act
        await Install(Command());

        // Assert: the record has no other trace once the handler returns.
        _workspace.Received(1).DeleteUpdateRecord();
    }

    [Fact]
    public async Task Handle_AnInstallerThatEndsWell_KeepsTheRecordForTheNewVersion()
    {
        // Act
        await Install(Command());

        // Assert: the new version reads it to log its update and to tell Setup's own start from a player's.
        _workspace.DidNotReceive().DeleteUpdateRecord();
    }

    [Fact]
    public async Task Handle_AStartedInstaller_ReleasesTheHeldFileBeforeItWaits()
    {
        // Act
        await Install(Command());

        // Assert: Setup reads the file again by path, so the hold must end once it runs.
        Received.InOrder(() =>
        {
            _installer.Dispose();
            _startedInstaller.WaitForExitAsync(Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Handle_AnInstallerThatEnded_IsLetGo()
    {
        // Act
        await Install(Command());

        // Assert: the process handle has no other trace once the handler returns.
        _startedInstaller.Received(1).Dispose();
    }

    [Fact]
    public async Task Handle_AMatchingInstaller_WritesTheInstallStartedRecordBeforeTheStart()
    {
        // Act
        await Install(Command());

        // Assert: a failed install closes the app, and only this record tells the installer's restart to skip.
        Received.InOrder(() =>
        {
            _workspace.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.0");
            _installer.Start(Arg.Any<string>());
        });
    }

    [Fact]
    public async Task Handle_TheRecordCannotBeWritten_StartsNothingAndReturnsWhy()
    {
        // Arrange
        Error error = DomainErrors.AppUpdate.FileSystemError("update-record.json", "denied");
        _workspace.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, Arg.Any<string>()).Returns(Result.Failure(error));

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.ShouldBe(error);
        _installer.DidNotReceive().Start(Arg.Any<string>());
    }

    [Theory]
    [InlineData("checksum")]
    [InlineData("signature")]
    [InlineData("installer")]
    public async Task Handle_ADownloadFails_WritesTheDownloadFailedRecordForTheVersion(string step)
    {
        // Arrange
        FailDownload(step, DomainErrors.AppUpdate.TimedOut);

        // Act
        await Install(Command());

        // Assert: the record is how the next start knows to skip once; the result does not show it.
        _workspace.Received(1).WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0");
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("checksumFile")]
    [InlineData("start")]
    [InlineData("exitCode")]
    public async Task Handle_AFailureThatIsNoDownload_WritesNoDownloadFailedRecord(string failure)
    {
        // Arrange
        switch (failure)
        {
            case "signature":
                ReleaseHasSignature("not a signature");
                break;
            case "checksumFile":
                ReleaseHasChecksumFile("not a checksum");
                break;
            case "start":
                _installer.Start(Arg.Any<string>()).Returns(Result.Failure<IStartedInstaller>(DomainErrors.AppUpdate.InstallerStartFailed("no")));
                break;
            default:
                _startedInstaller.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(2);
                break;
        }

        // Act
        Result result = await Install(Command());

        // Assert
        result.IsFailure.ShouldBeTrue();
        _workspace.DidNotReceive().WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_AHashMismatch_WritesTheDownloadFailedRecordAndStartsNothing()
    {
        // Arrange: the whole installer came down for nothing, as with a failed download.
        _installer.Sha256Hex.Returns("bb" + Hash[2..]);

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.HashMismatchCode);
        _workspace.Received(1).WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0");
        _workspace.DidNotReceive().WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_TheDownloadFailedRecordCannotBeWritten_StillReturnsTheDownloadsError()
    {
        // Arrange
        FailDownload("installer", DomainErrors.AppUpdate.NetworkError("offline"));
        _workspace.WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, Arg.Any<string>())
            .Returns(Result.Failure(DomainErrors.AppUpdate.FileSystemError("update-record.json", "denied")));

        // Act
        Result result = await Install(Command());

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.NetworkErrorCode);
    }

    [Fact]
    public async Task Handle_AnInstallThatReachesTheInstaller_ReportsEveryStageInOrder()
    {
        // Arrange
        StageLog stages = new();

        // Act
        await Install(Command(stages));

        // Assert
        stages.Reported.ShouldBe([AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller, AppUpdateStage.WaitingForInstaller]);
    }

    [Fact]
    public async Task Handle_AFailedDownload_ReportsOnlyTheDownload()
    {
        // Arrange
        StageLog stages = new();
        FailDownload("installer", DomainErrors.AppUpdate.TimedOut);

        // Act
        await Install(Command(stages));

        // Assert: the start window keeps refusing the player's close, and never says the installer runs.
        stages.Reported.ShouldBe([AppUpdateStage.Downloading]);
    }

    [Fact]
    public async Task Handle_AStartThatFails_NeverReportsThatTheInstallerRuns()
    {
        // Arrange
        StageLog stages = new();
        _installer.Start(Arg.Any<string>()).Returns(Result.Failure<IStartedInstaller>(DomainErrors.AppUpdate.InstallerStartFailed("blocked")));

        // Act
        await Install(Command(stages));

        // Assert
        stages.Reported.ShouldNotContain(AppUpdateStage.WaitingForInstaller);
    }

    public static TheoryData<InstallAppUpdateCommand> CommandsThatAreRefused() =>
    [
        new(DesktopVersion.DevelopmentBuild, InstallerUri, ChecksumUri),
        new(null!, InstallerUri, ChecksumUri),
        new(Version, null!, ChecksumUri),
        new(Version, InstallerUri, null!),
        new(Version, ChecksumUri, InstallerUri),
        new(new DesktopVersion(0, 3, 1), InstallerUri, ChecksumUri),
        new(Version, new Uri("http://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"), ChecksumUri),
        new(Version, new Uri("https://evil.example.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"), ChecksumUri),
        new(Version, new Uri("https://user@github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"), ChecksumUri),
        new(Version, new Uri("https://github.com/someone/else/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"), ChecksumUri),
        new(Version, InstallerUri, new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256?x=1"))
    ];

    [Theory]
    [MemberData(nameof(CommandsThatAreRefused))]
    public async Task Handle_AnAddressOrVersionTheCheckWouldNeverOffer_IsAValidationErrorAndDownloadsNothing(
        InstallAppUpdateCommand command)
    {
        // Act
        Result result = await Install(command);

        // Assert
        result.Error.Type.ShouldBe(ErrorType.Validation);
        await _releaseClient.DidNotReceive().DownloadTextAsync(Arg.Any<Uri>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    public void Dispose() => _signer.Dispose();

    public InstallAppUpdateCommandHandlerTests()
    {
        _workspace.CreateDownloadFolder().Returns(Result.Success(DownloadFolder));
        _workspace.PrepareInstallerLogPathAsync(Arg.Any<CancellationToken>()).Returns(Result.Success(LogPath));
        ReleaseHasChecksumFile($"{Hash}  {InstallerName}\n");
        _releaseClient.DownloadFileAsync(
                Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<IProgress<OperationProgress>>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _installer.Sha256Hex.Returns(Hash);
        _installer.Start(Arg.Any<string>()).Returns(Result.Success(_startedInstaller));
        _startedInstaller.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(0);
        _opener.Open(Arg.Any<string>()).Returns(Result.Success(_installer));
        _workspace.WriteUpdateRecord(Arg.Any<AppUpdateRecordKind>(), Arg.Any<string>()).Returns(Result.Success());

        _sut = new InstallAppUpdateCommandHandler(
            _releaseClient,
            new ReleaseSignatureVerifier(_signer.SignersLine),
            _workspace,
            _opener,
            _progress,
            new InstallAppUpdateCommandValidator(),
            NullLogger<InstallAppUpdateCommandHandler>.Instance);
    }

    private static InstallAppUpdateCommand Command(IProgress<AppUpdateStage>? stages = null) =>
        new(Version, InstallerUri, ChecksumUri, stages);

    private InstallAppUpdateCommandHandler CreateHandler(ILogger<InstallAppUpdateCommandHandler> logger) =>
        new(
            _releaseClient,
            new ReleaseSignatureVerifier(_signer.SignersLine),
            _workspace,
            _opener,
            _progress,
            new InstallAppUpdateCommandValidator(),
            logger);

    private void FailDownload(string step, Error error)
    {
        switch (step)
        {
            case "checksum":
                _releaseClient.DownloadTextAsync(ChecksumUri, Arg.Any<long>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure<string>(error));
                break;
            case "signature":
                _releaseClient.DownloadTextAsync(SignatureUri, Arg.Any<long>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure<string>(error));
                break;
            default:
                _releaseClient.DownloadFileAsync(
                        Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<IProgress<OperationProgress>>(), Arg.Any<CancellationToken>())
                    .Returns(Result.Failure(error));
                break;
        }
    }

    /// <summary>The release's SHA-256 file, signed by the trusted test key, as the maintainer would sign it.</summary>
    private void ReleaseHasChecksumFile(string content)
    {
        _releaseClient.DownloadTextAsync(ChecksumUri, Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(content));
        ReleaseHasSignature(_signer.Sign(content));
    }

    private void ReleaseHasSignature(string signature) =>
        _releaseClient.DownloadTextAsync(SignatureUri, Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(signature));

    private Task<Result> Install(InstallAppUpdateCommand command) => _sut.Handle(command, CancellationToken.None).AsTask();

    /// <summary>Records each stage on the reporting thread, unlike <see cref="Progress{T}"/>, which posts it.</summary>
    private sealed class StageLog : IProgress<AppUpdateStage>
    {
        public List<AppUpdateStage> Reported { get; } = [];

        public void Report(AppUpdateStage value) => Reported.Add(value);
    }
}
