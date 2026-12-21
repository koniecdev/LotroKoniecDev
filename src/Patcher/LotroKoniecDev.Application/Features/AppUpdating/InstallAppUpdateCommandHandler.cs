using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.AppUpdating;

internal sealed partial class InstallAppUpdateCommandHandler : ICommandHandler<InstallAppUpdateCommand, Result>
{
    private readonly IGitHubReleaseClient _releaseClient;
    private readonly ReleaseSignatureVerifier _signatureVerifier;
    private readonly IAppUpdateWorkspace _workspace;
    private readonly IInstallerFileOpener _installerFileOpener;
    private readonly IProgress<OperationProgress> _progress;
    private readonly IValidator<InstallAppUpdateCommand> _validator;
    private readonly ILogger<InstallAppUpdateCommandHandler> _logger;

    public async ValueTask<Result> Handle(InstallAppUpdateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return Result.Failure(validationResult.ToValidationError(nameof(InstallAppUpdateCommand)));
        }

        command.Stage?.Report(AppUpdateStage.Downloading);
        Result<string> downloadFolder = _workspace.CreateDownloadFolder();
        if (downloadFolder.IsFailure)
        {
            return Result.Failure(NotInstalled(downloadFolder.Error));
        }

        Result installed = await InstallFromFolderAsync(command, downloadFolder.Value, cancellationToken);
        if (installed.IsFailure)
        {
            // After the held installer is released, so a refused file does not stay under the
            // installer's own name. An installer that ended with an error no longer needs its folder.
            _workspace.DeleteDownloadFolder(downloadFolder.Value);
        }

        return installed;
    }

    public InstallAppUpdateCommandHandler(
        IGitHubReleaseClient releaseClient,
        ReleaseSignatureVerifier signatureVerifier,
        IAppUpdateWorkspace workspace,
        IInstallerFileOpener installerFileOpener,
        IProgress<OperationProgress> progress,
        IValidator<InstallAppUpdateCommand> validator,
        ILogger<InstallAppUpdateCommandHandler> logger)
    {
        _releaseClient = releaseClient;
        _signatureVerifier = signatureVerifier;
        _workspace = workspace;
        _installerFileOpener = installerFileOpener;
        _progress = progress;
        _validator = validator;
        _logger = logger;
    }

    private async Task<Result> InstallFromFolderAsync(
        InstallAppUpdateCommand command, string downloadFolder, CancellationToken cancellationToken)
    {
        string installerName = DesktopReleasePolicy.InstallerAssetName(command.Version);

        Result<string> checksumFile = await _releaseClient.DownloadTextAsync(
            command.ChecksumUri, DesktopReleasePolicy.MaxChecksumFileBytes, cancellationToken);
        if (checksumFile.IsFailure)
        {
            return DownloadFailed(command.Version, checksumFile.Error);
        }

        // The command carries no address for the signature: the validator pins every address to the
        // version anyway, so one built from the version is the same one (ADR-0080).
        Uri signatureUri = DesktopReleasePolicy.DownloadUri(command.Version, DesktopReleasePolicy.SignatureAssetName(command.Version));
        Result<string> signatureFile = await _releaseClient.DownloadTextAsync(
            signatureUri, DesktopReleasePolicy.MaxSignatureFileBytes, cancellationToken);
        if (signatureFile.IsFailure)
        {
            return DownloadFailed(command.Version, signatureFile.Error);
        }

        // Checked before the text is parsed and before the installer is downloaded, so a release the
        // maintainer's key did not sign is never started (ADR-0080).
        Result signature = _signatureVerifier.Verify(checksumFile.Value, signatureFile.Value);
        if (signature.IsFailure)
        {
            LogSignatureInvalid(_logger, command.Version.ToString(), signature.Error.Message);
            return signature;
        }

        if (!DesktopReleasePolicy.TryParseChecksumFile(checksumFile.Value, installerName, out string? expectedHash))
        {
            // The release job always writes a valid file, so a broken one should never happen or means
            // the release was changed: a Warning, like a hash mismatch (#977).
            LogChecksumFileInvalid(_logger, installerName, command.Version.ToString());
            return Result.Failure(DomainErrors.AppUpdate.ChecksumFileInvalid(installerName));
        }

        string installerPath = Path.Combine(downloadFolder, installerName);
        Result download = await _releaseClient.DownloadFileAsync(
            command.InstallerUri, installerPath, DesktopReleasePolicy.MaxInstallerBytes, _progress, cancellationToken);
        if (download.IsFailure)
        {
            return DownloadFailed(command.Version, download.Error);
        }

        command.Stage?.Report(AppUpdateStage.StartingInstaller);
        Result<string> logPath = await _workspace.PrepareInstallerLogPathAsync(cancellationToken);
        if (logPath.IsFailure)
        {
            return Result.Failure(NotInstalled(logPath.Error));
        }

        Result<IOpenedInstaller> opened = _installerFileOpener.Open(installerPath);
        if (opened.IsFailure)
        {
            return Result.Failure(NotInstalled(opened.Error));
        }

        Result<IStartedInstaller> started = StartHeldInstaller(command.Version, opened.Value, installerName, expectedHash, logPath.Value);
        if (started.IsFailure)
        {
            return started;
        }

        using IStartedInstaller installer = started.Value;
        LogInstallerStarted(_logger, command.Version.ToString());
        command.Stage?.Report(AppUpdateStage.WaitingForInstaller);

        // Setup closes the app before it copies, so this await usually never ends: it ends when Setup
        // stops while the app still runs, which a success should never do.
        int exitCode = await installer.WaitForExitAsync(cancellationToken);
        if (exitCode != 0)
        {
            // A repair of the installed version would otherwise read as finished at the next start.
            _workspace.DeleteUpdateRecord();
            LogInstallerFailed(_logger, command.Version.ToString(), exitCode);
            return Result.Failure(DomainErrors.AppUpdate.InstallerFailed(exitCode));
        }

        return Result.Success();
    }

    /// <summary>
    /// The handle stays open until the installer has started, so Windows starts the bytes that were
    /// hashed, and it closes right after the start. Inno Setup's later reads of the file by path are not
    /// covered (spec 0016).
    /// </summary>
    private Result<IStartedInstaller> StartHeldInstaller(
        DesktopVersion version, IOpenedInstaller opened, string installerName, string expectedHash, string logPath)
    {
        using IOpenedInstaller installer = opened;
        if (!string.Equals(installer.Sha256Hex, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            // The whole installer came down for nothing, so the next start skips it once, as after a
            // failed download (owner decision of 2026-12-08 on #1679).
            LogHashMismatch(_logger, installerName, version.ToString());
            WriteDownloadFailedRecord(version);
            return Result.Failure<IStartedInstaller>(DomainErrors.AppUpdate.HashMismatch(installerName));
        }

        // Before the start: a failed install closes the app, and only this record tells the installer's
        // restart to skip the update instead of installing again (spec 0016, "The update record").
        Result record = _workspace.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, version.ToString());
        if (record.IsFailure)
        {
            LogRecordNotWritten(_logger, record.Error.Message);
            return Result.Failure<IStartedInstaller>(record.Error);
        }

        Result<IStartedInstaller> started = installer.Start(DesktopReleasePolicy.InstallerArguments(logPath));
        if (started.IsFailure)
        {
            // No install ran, and a repair of the installed version would otherwise read as finished.
            _workspace.DeleteUpdateRecord();
            return Result.Failure<IStartedInstaller>(NotInstalled(started.Error));
        }

        return started;
    }

    /// <summary>
    /// A failed or timed-out download makes the next start skip the update once, so a slow line does not
    /// wait for it at every start (owner decision of 2026-12-08 on #1679).
    /// </summary>
    private Result DownloadFailed(DesktopVersion version, Error error)
    {
        WriteDownloadFailedRecord(version);
        return Result.Failure(NotInstalled(error));
    }

    private void WriteDownloadFailedRecord(DesktopVersion version)
    {
        Result record = _workspace.WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, version.ToString());
        if (record.IsFailure)
        {
            LogRecordNotWritten(_logger, record.Error.Message);
        }
    }

    /// <summary>
    /// A refused host may be an attack, so it is a Warning; a failed download is the normal result of the
    /// player's network (#977).
    /// </summary>
    private Error NotInstalled(Error error)
    {
        if (error.Code == DomainErrors.AppUpdate.HostRefusedCode)
        {
            LogDownloadRefusedHost(_logger, error.Message);
        }
        else
        {
            LogNotInstalled(_logger, error.Code, error.Message);
        }

        return error;
    }

    [LoggerMessage(
        EventId = EventIds.AppUpdateHashMismatch,
        Level = LogLevel.Warning,
        Message = "The downloaded {FileName} for desktop release {Version} does not match its SHA-256 file; it was not started")]
    private static partial void LogHashMismatch(ILogger logger, string fileName, string version);

    /// <summary>A signature that does not verify means the release was changed or forged: a Warning.</summary>
    [LoggerMessage(
        EventId = EventIds.AppUpdateSignatureInvalid,
        Level = LogLevel.Warning,
        Message = "Desktop release {Version} was not installed: {Reason}")]
    private static partial void LogSignatureInvalid(ILogger logger, string version, string reason);

    [LoggerMessage(
        EventId = EventIds.AppUpdateChecksumFileInvalid,
        Level = LogLevel.Warning,
        Message = "The SHA-256 file of desktop release {Version} does not hold one hash for {FileName}; the installer was not downloaded")]
    private static partial void LogChecksumFileInvalid(ILogger logger, string fileName, string version);

    [LoggerMessage(
        EventId = EventIds.AppUpdateInstallerStarted,
        Level = LogLevel.Information,
        Message = "Started the installer of desktop release {Version}")]
    private static partial void LogInstallerStarted(ILogger logger, string version);

    [LoggerMessage(
        EventId = EventIds.AppUpdateInstallerNotStarted,
        Level = LogLevel.Information,
        Message = "The desktop app's update did not finish ({Code}): {Error}")]
    private static partial void LogNotInstalled(ILogger logger, string code, string error);

    /// <summary>
    /// Setup closes the app before it copies, so an exit code that reaches the app means Setup stopped
    /// early: something should look (#977).
    /// </summary>
    [LoggerMessage(
        EventId = EventIds.AppUpdateInstallerFailed,
        Level = LogLevel.Warning,
        Message = "The installer of desktop release {Version} ended with exit code {ExitCode}; see update-install.log")]
    private static partial void LogInstallerFailed(ILogger logger, string version, int exitCode);

    [LoggerMessage(
        EventId = EventIds.AppUpdateRecordNotWritten,
        Level = LogLevel.Warning,
        Message = "The desktop app could not write its update record: {Error}")]
    private static partial void LogRecordNotWritten(ILogger logger, string error);

    [LoggerMessage(
        EventId = EventIds.AppUpdateDownloadHostRefused,
        Level = LogLevel.Warning,
        Message = "The desktop app's update refused a download from outside GitHub: {Error}")]
    private static partial void LogDownloadRefusedHost(ILogger logger, string error);
}
