namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>Everything a report is built from, before the scrubber. It never leaves the computer.</summary>
/// <param name="EventId">The report's number. A retry keeps it, so Sentry never counts one report twice.</param>
/// <param name="LogText">The last lines of the log, or an empty text when they could not be read.</param>
/// <param name="IsSentAutomatically">A crash report the player agreed to send with no click (spec 0021).</param>
public sealed record ErrorReportDraft(
    Guid EventId,
    ErrorReportFailure Failure,
    DateTimeOffset OccurredAt,
    bool IsCrash,
    ErrorReportVersions Versions,
    string LogText,
    bool IsSentAutomatically = false)
{
    /// <summary>The name Sentry shows for the log: a failed update sends the installer's log (#1723).</summary>
    public string AttachmentFileName { get; init; } = ErrorReportPayload.AppLogFileName;

    /// <summary>How many of the log's last lines the report keeps once the names are gone.</summary>
    public int MaxLogLines { get; init; } = DesktopLogTail.MaxLines;
}
