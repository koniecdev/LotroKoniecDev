namespace LotroKoniecDev.Application.Features.AppUpdating;

/// <summary>
/// How far an update has come, for the start window's text and for the closes it refuses (spec 0016).
/// </summary>
public enum AppUpdateStage
{
    /// <summary>The release's three files are being downloaded and checked.</summary>
    Downloading,

    /// <summary>The installer is about to start. The app writes its update record here.</summary>
    StartingInstaller,

    /// <summary>The installer runs. It closes the app before it replaces the app's files.</summary>
    WaitingForInstaller
}
