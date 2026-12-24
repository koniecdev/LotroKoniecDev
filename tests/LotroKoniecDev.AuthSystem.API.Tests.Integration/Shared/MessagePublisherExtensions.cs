using System.Diagnostics;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using RabbitMQ.Client.Exceptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

internal static class MessagePublisherExtensions
{
    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// The publisher gives up on a broker that does not answer after 10 seconds for a connect and 20 for a
    /// declaration, because in production the relay tries again. A test that publishes directly has no relay,
    /// so this tries again until <see cref="RabbitMqBrokerFixture.WaitLimit"/> (#1471). Both limits end before
    /// the message is sent, so it never goes out twice. A refused message fails at once.
    /// </summary>
    public static async Task PublishWhenReachableAsync(
        this IMessagePublisher publisher,
        string exchange,
        string routingKey,
        string type,
        string payload,
        Guid messageId)
    {
        Stopwatch elapsed = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                await publisher.PublishAsync(exchange, routingKey, type, payload, messageId, CancellationToken.None);
                return;
            }
            catch (Exception exception) when (
                exception is BrokerUnreachableException or OperationCanceledException
                && elapsed.Elapsed < RabbitMqBrokerFixture.WaitLimit)
            {
                await Task.Delay(RetryPause);
            }
        }
    }
}
