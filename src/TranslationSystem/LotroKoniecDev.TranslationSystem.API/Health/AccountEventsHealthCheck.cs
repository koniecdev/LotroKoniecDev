using LotroKoniecDev.TranslationSystem.API.Messaging;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LotroKoniecDev.TranslationSystem.API.Health;

/// <summary>
/// Says whether the account event consumer is attached to its queue (#1087). It reads what the consumer
/// last saw and opens no connection, so it says "not attached" until the first look, 30 seconds after an
/// attach. A parked message does not count: one old message would hide a real outage in the daily ping, and
/// it has an alert of its own.
/// </summary>
internal sealed class AccountEventsHealthCheck : IHealthCheck
{
    private readonly AccountConsumerStatus _consumerStatus;

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(_consumerStatus.IsAttached
            ? HealthCheckResult.Healthy($"Attached to queue {AccountEventsTopology.ErasedQueue}")
            : HealthCheckResult.Unhealthy($"Not attached to queue {AccountEventsTopology.ErasedQueue}"));

    public AccountEventsHealthCheck(AccountConsumerStatus consumerStatus)
    {
        _consumerStatus = consumerStatus;
    }
}
