using System.Diagnostics;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

internal static class MessagePublisherExtensions
{
    // The AMQP numbers of the exchange and queue methods. The publisher calls them only to declare.
    private const int ExchangeClassId = 40;
    private const int QueueClassId = 50;

    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Well below the publisher's shortest limit of 10 seconds. A failure that comes sooner is not a wait that
    /// ran out, so trying again would hide a defect of the publisher.
    /// </summary>
    private static readonly TimeSpan ShortestTimedOutAttempt = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Tries again like the relay in production when the broker does not answer within the publisher's own
    /// limit, 10 seconds for a connect and 20 for a declaration (#1471), or cannot create a queue yet (#1856).
    /// Nothing is sent at that point, so the message never goes out twice, and any other failure is thrown at
    /// once. The publisher waits for the confirmation with no limit, so
    /// <see cref="RabbitMqBrokerFixture.WaitLimit"/> ends everything.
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
        Exception? lastAnswer = null;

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
                lastAnswer = exception is OperationCanceledException ? lastAnswer : exception;
                throw new TimeoutException(
                    $"The broker did not take the {type} message within {RabbitMqBrokerFixture.WaitLimit.TotalSeconds:0} s. "
                    + $"The publisher first creates the queues {RabbitMqTopology.EmailQueue}, "
                    + $"{RabbitMqTopology.EmailDeadLetterQueue}. The broker's last answer: {lastAnswer?.Message ?? "none"}",
                    lastAnswer ?? exception);
            }
            catch (Exception exception) when (
                IsRefusedDeclaration(exception)
                || exception is BrokerUnreachableException or OperationCanceledException
                && elapsed.Elapsed - attemptStart >= ShortestTimedOutAttempt)
            {
                lastAnswer = exception is OperationCanceledException ? lastAnswer : exception;
                await Task.Delay(RetryPause);
            }
        }
    }

    private static bool IsRefusedDeclaration(Exception exception) =>
        exception is OperationInterruptedException
        {
            ShutdownReason: { ReplyCode: Constants.InternalError, ClassId: ExchangeClassId or QueueClassId }
        };
}
