using LotroKoniecDev.Application.Features.UsageStatistics;

namespace LotroKoniecDev.Application.Abstractions;

public interface IUsageSessionSender
{
    /// <summary>The same failures as a report: no network, the limit (429), or another refusal.</summary>
    Task<Result> SendAsync(UsageSessionUpdate update, CancellationToken cancellationToken);
}
