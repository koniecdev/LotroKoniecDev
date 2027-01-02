using System.Threading.Channels;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Creates the queues on a broker a test has just started, and waits while the broker cannot (#1856). On a
/// busy machine the broker can give up on a new quorum queue. It then closes the whole connection, so every
/// try opens a new one.
/// </summary>
/// <remarks>
/// A wait that runs out can mean a stuck broker: RabbitMQ sometimes leaves a half-made queue behind, and then
/// refuses that name on every try.
/// </remarks>
internal static class BrokerReadiness
{
    /// <summary>
    /// What the client reports when the connection is lost and the broker said nothing.
    /// </summary>
    private const int NoReplyCode = 0;

    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// A host's factory calls it before the host starts. A client that declares a queue while another client is
    /// still creating it is told that the queue is there, and the broker then refuses its first message.
    /// </summary>
    /// <param name="connect">The connection's own limits must not be shorter than <paramref name="waitLimit"/>.</param>
    public static Task DeclareWhenReadyAsync(
        Func<CancellationToken, Task<IConnection>> connect,
        Func<IChannel, CancellationToken, Task> declare,
        IReadOnlyList<string> queues,
        TimeSpan waitLimit) =>
        TryUntilReadyAsync(
            cancellationToken => DeclareOnceAsync(connect, declare, cancellationToken),
            IsNotReadyYet,
            $"The broker was not ready to create the queues {string.Join(", ", queues)}",
            waitLimit);

    /// <summary>
    /// Tries again while <paramref name="isNotReadyYet"/> accepts the failure, and throws any other one at once.
    /// </summary>
    /// <param name="failure">The start of the message at the limit: what the broker did not do, with the queues.</param>
    public static async Task TryUntilReadyAsync(
        Func<CancellationToken, Task> attempt,
        Func<Exception, bool> isNotReadyYet,
        string failure,
        TimeSpan waitLimit)
    {
        using CancellationTokenSource limit = new(waitLimit);
        Exception? lastAnswer = null;

        while (true)
        {
            try
            {
                await attempt(limit.Token);
                return;
            }
            catch (Exception exception) when (limit.IsCancellationRequested)
            {
                lastAnswer = LastAnswer(lastAnswer, exception);
                throw new TimeoutException(
                    $"{failure} within {waitLimit.TotalSeconds:0} s. The broker's last answer: {lastAnswer?.Message ?? "none"}",
                    lastAnswer ?? exception);
            }
            catch (Exception exception) when (isNotReadyYet(exception))
            {
                lastAnswer = LastAnswer(lastAnswer, exception);
                await Task.Delay(RetryPause);
            }
        }
    }

    private static async Task DeclareOnceAsync(
        Func<CancellationToken, Task<IConnection>> connect,
        Func<IChannel, CancellationToken, Task> declare,
        CancellationToken cancellationToken)
    {
        // Closing the connection closes its channel too. Disposing the channel first would wait for a silent
        // broker once more, as long as the connection's own limit.
        await using IConnection connection = await connect(cancellationToken);
        IChannel channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
        await declare(channel, cancellationToken);
    }

    /// <summary>
    /// A wrong declaration comes back as 404 or 406, and trying again would only hide it. The client throws a
    /// <see cref="ChannelClosedException"/> when the connection breaks between two calls.
    /// </summary>
    private static bool IsNotReadyYet(Exception exception) =>
        exception is BrokerUnreachableException
            or ChannelClosedException
            or OperationInterruptedException { ShutdownReason.ReplyCode: NoReplyCode or Constants.InternalError };

    /// <summary>
    /// A wait that ran out is no answer. A failed connect looks the same for a silent broker and for one that
    /// refuses it, so it never replaces an earlier answer.
    /// </summary>
    private static Exception? LastAnswer(Exception? earlier, Exception exception) =>
        exception switch
        {
            OperationCanceledException => earlier,
            BrokerUnreachableException => earlier ?? exception,
            _ => exception
        };
}
