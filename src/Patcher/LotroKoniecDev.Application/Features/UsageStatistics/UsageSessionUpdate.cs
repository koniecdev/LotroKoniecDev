namespace LotroKoniecDev.Application.Features.UsageStatistics;

/// <summary>One session update, as Sentry's <c>session</c> item carries it (spec 0021).</summary>
/// <param name="Init">
/// Whether this update counts the session. One update of a session carries it, and a second only when the answer to
/// the first was lost (spec 0021, "Known gaps").
/// </param>
/// <param name="AppVersion">The version of the run the session belongs to, which an update can replace before the next start.</param>
public sealed record UsageSessionUpdate(
    Guid SessionId,
    Guid InstallationId,
    bool Init,
    DateTimeOffset StartedAt,
    DateTimeOffset Timestamp,
    UsageSessionStatus Status,
    int Errors,
    string AppVersion);
