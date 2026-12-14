using LotroKoniecDev.Application.Features.UsageStatistics;

namespace LotroKoniecDev.Application.Abstractions;

/// <summary>The one file the usage statistics keep, only while the player allows them (spec 0021).</summary>
public interface IUsageSessionStore
{
    /// <returns><c>null</c> when there is no file; a failure when it cannot be read or is not a record.</returns>
    Result<UsageSessionRecord?> Read();

    /// <summary>Replaces the whole file at once.</summary>
    Result Write(UsageSessionRecord record);

    /// <summary>Succeeds when there is no file afterwards, also when there was none.</summary>
    Result Delete();
}
