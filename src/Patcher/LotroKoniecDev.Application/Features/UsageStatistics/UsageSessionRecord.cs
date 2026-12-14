namespace LotroKoniecDev.Application.Features.UsageStatistics;

/// <summary>What <c>data\session.json</c> holds (spec 0021).</summary>
/// <param name="AppVersion">The version the installation id belongs to. Each version gets a new id (owner decision 2 on #1675).</param>
/// <param name="Current">The session of the last run that had one, until the next start closes it.</param>
/// <param name="Pending">The updates that wait to be sent, oldest first.</param>
public sealed record UsageSessionRecord(
    string AppVersion,
    Guid InstallationId,
    UsageSessionState? Current,
    IReadOnlyList<UsageSessionUpdate> Pending);
