namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

public enum ErrorReportState
{
    /// <summary>Nothing failed, so there is nothing to report.</summary>
    Hidden,
    Ready,
    Sending,
    Sent,
    Failed
}
