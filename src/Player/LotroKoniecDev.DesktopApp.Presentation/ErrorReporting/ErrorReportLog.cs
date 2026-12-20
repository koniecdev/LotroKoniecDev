namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>Which log a report carries (spec 0020, "What a report holds").</summary>
public enum ErrorReportLog
{
    /// <summary>The app's own log.</summary>
    App,

    /// <summary>The installer's log of the last update attempt, for a failed update (#1723).</summary>
    Installer
}
