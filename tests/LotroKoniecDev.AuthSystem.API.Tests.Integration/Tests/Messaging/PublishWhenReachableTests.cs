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
/// with a wrong rule. What happens at the limit is in <c>BrokerReadinessTests</c>.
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
        Answer(() => Task.FromException(Refused(Constants.InternalError, classId)));

        await PublishAsync();

        _tries.ShouldBe(2);
    }

    [Fact]
    public async Task PublishWhenReachableAsync_ThePublishersOwnLimitRanOut_TriesAgain()
    {
        Answer(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5.2));
            throw new OperationCanceledException("The publisher gave up on a silent broker.");
        });

        await PublishAsync();

        _tries.ShouldBe(2);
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
        new BrokerUnreachableException(new IOException("Connection refused"))
    };

    [Theory]
    [MemberData(nameof(FailuresToReport))]
    public async Task PublishWhenReachableAsync_AnyOtherFailure_ThrowsItAfterOneTry(Exception failure)
    {
        Answer(() => Task.FromException(failure));

        Exception exception = await Should.ThrowAsync<Exception>(PublishAsync);

        exception.ShouldBe(failure);
        _tries.ShouldBe(1);
    }

    private static OperationInterruptedException Refused(int replyCode, int classId) =>
        new(new ShutdownEventArgs(
            ShutdownInitiator.Peer, (ushort)replyCode, "The broker's answer.", (ushort)classId, methodId: 10));

    /// <summary>
    /// The second try always succeeds.
    /// </summary>
    private void Answer(Func<Task> firstTry) =>
        _publisher.PublishAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<Guid>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => ++_tries == 1 ? firstTry() : Task.CompletedTask);

    private Task PublishAsync() =>
        _publisher.PublishWhenReachableAsync(
                RabbitMqTopology.EmailsExchange,
                RabbitMqTopology.EmailConfirmationRoutingKey,
                type: "EmailConfirmationRequested",
                payload: "{}",
                Guid.NewGuid())
            .WaitAsync(TestLimit);
}
