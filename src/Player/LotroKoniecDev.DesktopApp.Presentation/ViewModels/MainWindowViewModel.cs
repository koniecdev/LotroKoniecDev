using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>The state the main window shows. No code reads the two versions, so both lines show „—”.</summary>
public sealed class MainWindowViewModel
{
    public const string UnknownValue = "—";

    public string GameVersion { get; } = UnknownValue;

    public string PatchVersion { get; } = UnknownValue;

    public string RiskNotice { get; } = PlayerNotices.Risk;

    public string LauncherNotice { get; } = PlayerNotices.Launcher;

    public ProgressBarViewModel Progress { get; }

    public GameFolderViewModel GameFolder { get; }

    public SettingsViewModel Settings { get; }

    public PatchAndPlayViewModel PatchAndPlay { get; }

    /// <summary>What the start window says about the update (spec 0016), or <c>null</c> when it has nothing to say.</summary>
    public string? UpdateStatusText { get; private set; }

    public bool IsUpdateStatusVisible => UpdateStatusText is not null;

    public ErrorReportViewModel UpdateReport { get; }

    /// <summary>The crash report the start window sent with the player's consent (spec 0021). Hidden when there is none.</summary>
    public ErrorReportViewModel CrashReport { get; private set; }

    /// <summary>The player is choosing now, so a disk scan that is still running must not choose for them.</summary>
    public SettingsViewModel OpenSettings()
    {
        GameFolder.DropPendingScan();
        Settings.BeginEdit();
        return Settings;
    }

    /// <summary>The start window hands over before the main window is built, so the line needs no change notice.</summary>
    public void ShowUpdateStatus(string? text, ErrorReportFailure? failure = null, ErrorReportLog log = ErrorReportLog.App)
    {
        UpdateStatusText = text;
        if (failure is not null)
        {
            UpdateReport.Offer(failure, log);
        }
    }

    /// <summary>The start window hands it over before the main window is built, so the panel needs no change notice.</summary>
    public void ShowAutomaticCrashReport(ErrorReportViewModel report)
    {
        ArgumentNullException.ThrowIfNull(report);

        CrashReport = report;
    }

    public MainWindowViewModel(
        ProgressBarViewModel progress,
        GameFolderViewModel gameFolder,
        SettingsViewModel settings,
        PatchAndPlayViewModel patchAndPlay,
        ErrorReportViewModel updateReport,
        ErrorReportViewModel crashReport)
    {
        Progress = progress;
        GameFolder = gameFolder;
        Settings = settings;
        PatchAndPlay = patchAndPlay;
        UpdateReport = updateReport;
        CrashReport = crashReport;
    }
}
