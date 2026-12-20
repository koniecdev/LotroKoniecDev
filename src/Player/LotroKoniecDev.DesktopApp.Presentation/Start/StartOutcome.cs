using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

namespace LotroKoniecDev.DesktopApp.Presentation.Start;

/// <summary>How the start window ends: it hands over to the main window, or the app ends.</summary>
/// <param name="Reason">The Polish line the main window shows about the update, or <c>null</c>.</param>
/// <param name="Failure">What the player can report next to that line (spec 0020), or <c>null</c>.</param>
/// <param name="Log">The log that report carries: the installer's for a failed update (#1723).</param>
public sealed record StartOutcome(
    bool EndsTheApp,
    string? Reason,
    ErrorReportFailure? Failure = null,
    ErrorReportLog Log = ErrorReportLog.App)
{
    /// <summary>The installer ended with success while the app still ran. It starts the new version itself.</summary>
    public static StartOutcome EndApp { get; } = new(true, null);

    public static StartOutcome HandOver(string? reason, ErrorReportFailure? failure = null, ErrorReportLog log = ErrorReportLog.App) =>
        new(false, reason, failure, log);
}
