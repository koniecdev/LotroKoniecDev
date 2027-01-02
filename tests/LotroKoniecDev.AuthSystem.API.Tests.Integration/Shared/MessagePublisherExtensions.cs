using System.Diagnostics;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using LotroKoniecDev.Tests.Shared;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

internal static class MessagePublisherExtensions
{
    /// <summary>
    /// The AMQP number of the exchange methods. The publisher calls one only to declare.
    /// </summary>
    private const int ExchangeClassId = 40;

    /// <summary>
    /// The AMQP number of the queue methods. The publisher calls them only to declare.
    /// </summary>
    private const int QueueClassId = 50;

    /// <summary>
    /// Well below the publisher's shortest limit of 10 seconds. A failure that comes sooner is not a wait that
    /// ran out, so trying again would hide a defect of the publisher.
    /// </summary>
    private static readonly TimeSpan ShortestTimedOutAttempt = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Tries again like the relay in production when the broker does not answer within the publisher's own
    /// limit, 10 seconds for a connect and 20 for a declaration (#1471), cannot create a queue yet, or refuses
    /// the message (#1856). No queue has the message at that point, so it never goes out twice, and any other
    /// failure is thrown at once. The publisher waits for the confirmation with no limit, so
    /// <paramref name="waitLimit"/> ends everything.
    /// </summary>
    /// <param name="waitLimit"><see cref="RabbitMqBrokerFixture.WaitLimit"/> when not given.</param>
    public static async Task PublishWhenReachableAsync(
        this IMessagePublisher publisher,
        string exchange,
        string routingKey,
        string type,
        string payload,
        Guid messageId,
        TimeSpan? waitLimit = null)
    {
        long attemptStart = 0;

        await BrokerReadiness.TryUntilReadyAsync(
            cancellationToken =>
            {
                attemptStart = Stopwatch.GetTimestamp();
                return publisher.PublishAsync(exchange, routingKey, type, payload, messageId, cancellationToken);
            },
            exception => IsRefusedDeclaration(exception)
                || IsRefusedMessage(exception)
                || IsTimedOut(exception, Stopwatch.GetElapsedTime(attemptStart)),
            $"The broker did not take the {type} message (queues {RabbitMqTopology.EmailQueue}, "
            + $"{RabbitMqTopology.EmailDeadLetterQueue})",
            waitLimit ?? RabbitMqBrokerFixture.WaitLimit);
    }

    private static bool IsRefusedDeclaration(Exception exception) =>
        exception is OperationInterruptedException
        {
            ShutdownReason: { ReplyCode: Constants.InternalError, ClassId: ExchangeClassId or QueueClassId }
        };

    /// <summary>
    /// The broker can still be creating the queue for a try that timed out. The next try is then told that the
    /// queue is there, and its message is refused. A message with no route is a <see cref="MessageNotRoutedException"/>.
    /// </summary>
    private static bool IsRefusedMessage(Exception exception) =>
        exception is PublishException { IsReturn: false };

    private static bool IsTimedOut(Exception exception, TimeSpan attemptDuration) =>
        exception is BrokerUnreachableException or OperationCanceledException
        && attemptDuration >= ShortestTimedOutAttempt;
}
