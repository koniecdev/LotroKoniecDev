using LotroKoniecDev.Application.Abstractions;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>The two logs a report can carry. The exe builds it from the reader of each log.</summary>
public sealed class ErrorReportLogSources
{
    public ErrorReportLogSource App { get; }

    public ErrorReportLogSource Installer { get; }

    public ErrorReportLogSource For(ErrorReportLog log) => log switch
    {
        ErrorReportLog.App => App,
        ErrorReportLog.Installer => Installer,
        _ => throw new ArgumentOutOfRangeException(nameof(log), log, "No such log.")
    };

    public ErrorReportLogSources(IDesktopLogReader appLog, IDesktopLogReader installerLog)
    {
        App = ErrorReportLogSource.ForAppLog(appLog);
        Installer = ErrorReportLogSource.ForInstallerLog(installerLog);
    }
}
