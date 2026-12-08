using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.AppUpdating;

/// <summary>
/// Downloads a desktop release, checks the maintainer's signature over its SHA-256 file (ADR-0080) and
/// the installer against that file, starts it and waits for it to end (spec 0016). The installer
/// closes the app before it copies, so the handler returns only when the installer ends with the app
/// still running: with an error, or, should that ever happen, with success.
/// </summary>
/// <param name="Stage">Where the handler reports each <see cref="AppUpdateStage"/> it enters.</param>
public sealed record InstallAppUpdateCommand(
    DesktopVersion Version,
    Uri InstallerUri,
    Uri ChecksumUri,
    IProgress<AppUpdateStage>? Stage = null) : ICommand<Result>;
