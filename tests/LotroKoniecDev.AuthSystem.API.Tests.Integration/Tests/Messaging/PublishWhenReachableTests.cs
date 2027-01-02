using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using NSubstitute;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Messaging;

/// <summary>
/// When <see cref="MessagePublisherExtensions.PublishWhenReachableAsync"/> may try again, on a stub publisher
/// (#1856). A healthy broker never refuses a queue, so <see cref="RabbitMqMessagePublisherTests"/> stays green
/// with a wrong rule. The wait itself is in <c>BrokerReadinessTests</c>.
/// </summary>
public sealed class PublishWhenReachableTests
{
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(30);

    private readonly IMessagePublisher _publisher = Substitute.For<IMessagePublisher>();
    private int _tries;

    [Theory]
    [InlineData(40)]
    [InlineData(50)]
    public async Task PublishWhenReachableAsync_BrokerCannotCreateAQueueYet_TriesAgain(int classId)
    {
        Answer(_ => Task.FromException(Refused(Constants.InternalError, classId)));

        await PublishAsync();

        _tries.ShouldBe(2);
    }

    [Fact]
    public async Task PublishWhenReachableAsync_BrokerRefusesTheMessage_TriesAgain()
    {
        Answer(_ => Task.FromException(new PublishException(publishSequenceNumber: 1, isReturn: false)));

        await PublishAsync();

        _tries.ShouldBe(2);
    }

    /// <summary>
    /// How the real publisher reports its limit on a declaration, and its limit on a connect.
    /// </summary>
    public static TheoryData<Exception> OwnLimitsThatRanOut() => new()
    {
        new OperationCanceledException("The publisher gave up on a silent broker."),
        new BrokerUnreachableException(new OperationCanceledException("The handshake timed out."))
    };

    [Theory]
    [MemberData(nameof(OwnLimitsThatRanOut))]
    public async Task PublishWhenReachableAsync_ThePublishersOwnLimitRanOut_TriesAgain(Exception failure)
    {
        Answer(async _ =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5.2));
            throw failure;
        });

        await PublishAsync();

        _tries.ShouldBe(2);
    }

    /// <summary>
    /// The publisher waits for the confirmation with no limit of its own.
    /// </summary>
    [Fact]
    public async Task PublishWhenReachableAsync_BrokerNeverConfirms_ThrowsAtTheLimitWithTheQueuesAndTheTime()
    {
        Answer(cancellationToken => Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken));

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(
            () => PublishAsync(waitLimit: TimeSpan.FromSeconds(1)));

        exception.Message.ShouldContain($"queues {RabbitMqTopology.EmailQueue}, {RabbitMqTopology.EmailDeadLetterQueue}");
        exception.Message.ShouldContain("within 1 s");
    }

    /// <summary>
    /// A 541 that names no exchange or queue method can come after the message went out. A connect that fails at
    /// once is no wait that ran out.
    /// </summary>
    public static TheoryData<Exception> FailuresToReport() => new()
    {
        Refused(Constants.InternalError, classId: 60),
        Refused(Constants.InternalError, classId: 0),
        Refused(Constants.PreconditionFailed, classId: 50),
        Refused(Constants.NotFound, classId: 40),
        Refused(replyCode: 0, classId: 0),
        new PublishException(publishSequenceNumber: 1, isReturn: true),
        new MessageNotRoutedException(RabbitMqTopology.EmailsExchange, "billing.invoice"),
        new BrokerUnreachableException(new IOException("Connection refused"))
    };

    [Theory]
    [MemberData(nameof(FailuresToReport))]
    public async Task PublishWhenReachableAsync_AnyOtherFailure_ThrowsItAfterOneTry(Exception failure)
    {
        Answer(_ => Task.FromException(failure));

        Exception exception = await Should.ThrowAsync<Exception>(() => PublishAsync());

        exception.ShouldBe(failure);
        _tries.ShouldBe(1);
    }

    [Fact]
    public async Task PublishWhenReachableAsync_ThePublisherCancelsAtOnce_ThrowsAfterOneTry()
    {
        Answer(_ => Task.FromException(new OperationCanceledException("A defect of the publisher.")));

        await Should.ThrowAsync<OperationCanceledException>(() => PublishAsync());

        _tries.ShouldBe(1);
    }

    /// <summary>
    /// Every try is timed on its own, so a slow try does not make the quick failure after it look slow.
    /// </summary>
    [Fact]
    public async Task PublishWhenReachableAsync_QuickFailureAfterASlowTry_ThrowsItAfterTwoTries()
    {
        int tries = 0;
        Exception quickFailure = new BrokerUnreachableException(new IOException("Connection refused"));
        _publisher.PublishAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<Guid>(),
                Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                if (++tries > 1)
                {
                    throw quickFailure;
                }

                await Task.Delay(TimeSpan.FromSeconds(5.2));
                throw new OperationCanceledException("The publisher gave up on a silent broker.");
            });

        Exception exception = await Should.ThrowAsync<Exception>(() => PublishAsync());

        exception.ShouldBe(quickFailure);
        tries.ShouldBe(2);
    }

    private static OperationInterruptedException Refused(int replyCode, int classId) =>
        new(new ShutdownEventArgs(
            ShutdownInitiator.Peer, (ushort)replyCode, "The broker's answer.", (ushort)classId, methodId: 10));

    /// <summary>
    /// The second try always succeeds.
    /// </summary>
    private void Answer(Func<CancellationToken, Task> firstTry) =>
        _publisher.PublishAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<Guid>(),
                Arg.Any<CancellationToken>())
            .Returns(call => ++_tries == 1 ? firstTry(call.Arg<CancellationToken>()) : Task.CompletedTask);

    private Task PublishAsync(TimeSpan? waitLimit = null) =>
        _publisher.PublishWhenReachableAsync(
                RabbitMqTopology.EmailsExchange,
                RabbitMqTopology.EmailConfirmationRoutingKey,
                type: "EmailConfirmationRequested",
                payload: "{}",
                Guid.NewGuid(),
                waitLimit)
            .WaitAsync(TestLimit);
}
