using LotroKoniecDev.Application.Features.UsageStatistics;

namespace LotroKoniecDev.Application.Abstractions;

public interface IUsageSessionSender
{
    /// <summary>
    /// No network, the limit (429), Sentry's own trouble (any 5xx, as <c>ServerError</c>, which a report never gets), or
    /// another refusal. The queue tries the first three again later and drops an update only on the last.
    /// </summary>
    Task<Result> SendAsync(UsageSessionUpdate update, CancellationToken cancellationToken);
}
