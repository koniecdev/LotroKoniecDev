using System.Diagnostics;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using RabbitMQ.Client.Exceptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

internal static class MessagePublisherExtensions
{
    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Well below the publisher's shortest limit of 10 seconds. A failure that comes sooner is not a wait that
    /// ran out, so trying again would hide a defect of the publisher.
    /// </summary>
    private static readonly TimeSpan ShortestTimedOutAttempt = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The publisher gives up on a broker that does not answer after 10 seconds for a connect and 20 for a
    /// declaration, because in production the relay tries again. A test that publishes directly has no relay,
    /// so this tries again until <see cref="RabbitMqBrokerFixture.WaitLimit"/> (#1471). Both limits end before
    /// the message is sent, so it never goes out twice. Any other failure is thrown at once. The publisher
    /// waits for the broker's confirmation with no limit of its own, so the same limit ends that wait too.
    /// </summary>
    public static async Task PublishWhenReachableAsync(
        this IMessagePublisher publisher,
        string exchange,
        string routingKey,
        string type,
        string payload,
        Guid messageId)
    {
        using CancellationTokenSource limit = new(RabbitMqBrokerFixture.WaitLimit);
        Stopwatch elapsed = Stopwatch.StartNew();

        while (true)
        {
            TimeSpan attemptStart = elapsed.Elapsed;
            try
            {
                await publisher.PublishAsync(exchange, routingKey, type, payload, messageId, limit.Token);
                return;
            }
            catch (Exception exception) when (limit.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The broker did not take the {type} message within {RabbitMqBrokerFixture.WaitLimit.TotalSeconds:0} s.",
                    exception);
            }
            catch (Exception exception) when (
                exception is BrokerUnreachableException or OperationCanceledException
                && elapsed.Elapsed - attemptStart >= ShortestTimedOutAttempt)
            {
                await Task.Delay(RetryPause);
            }
        }
    }
}
