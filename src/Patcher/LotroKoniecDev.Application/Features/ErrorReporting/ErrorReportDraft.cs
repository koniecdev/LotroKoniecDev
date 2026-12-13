namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>Everything a report is built from, before the scrubber. It never leaves the computer.</summary>
/// <param name="EventId">The report's number. A retry keeps it, so Sentry never counts one report twice.</param>
/// <param name="LogText">The last lines of the log, or an empty text when they could not be read.</param>
public sealed record ErrorReportDraft(
    Guid EventId,
    ErrorReportFailure Failure,
    DateTimeOffset OccurredAt,
    bool IsCrash,
    ErrorReportVersions Versions,
    string LogText);
