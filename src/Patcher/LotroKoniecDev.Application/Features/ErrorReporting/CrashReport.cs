namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>What a run that crashed leaves for the next start (spec 0020). The values are raw: the scrubber runs later.</summary>
/// <param name="Versions">Those of the run that crashed. An update can replace the app before the next start.</param>
/// <param name="LogLength">The length of the log in bytes at the crash, so the report holds that run's lines.</param>
public sealed record CrashReport(
    ErrorReportFailure Failure,
    DateTimeOffset OccurredAt,
    ErrorReportVersions Versions,
    long LogLength);
