using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.Core;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.IntegrationEvents;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Features.Translators;
using LotroKoniecDev.TranslationSystem.API.Messaging;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Messaging;

/// <summary>
/// Pins how the consumer settles each delivery, that no pause outlives the broker's consumer timeout,
/// and that it stays attached (ADR-0065 §4): after a failed attach, a closed channel or a cancelled
/// subscription it attaches again without leaving the old connection behind, and only the host's stop
/// ends it. The pauses run on a fake clock, so each test can check exactly which pause follows which
/// failure (#1223). The metrics the alerts read follow every look at the broker (#1087).
/// </summary>
public sealed class AccountErasedConsumerTests
{
    private const ulong DeliveryTag = 42;
    private const string ConsumerTag = "account-consumer";

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OneMillisecond = TimeSpan.FromMilliseconds(1);

    private static readonly TimeSpan[] PausesUpToTheLastAndOnceMore =
    [
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(15)
    ];

    private readonly TimerWatchingTimeProvider _clock = new();
    private readonly IMeterFactory _meterFactory =
        new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly AccountConsumerStatus _status;

    [Fact]
    public void RetryBackoffs_EveryPause_StaysUnderTheBrokerConsumerTimeout()
    {
        // RabbitMQ closes the channel when an ack takes longer than consumer_timeout (30 minutes by
        // default; compose keeps it). A lost channel counts against the delivery limit.
        TimeSpan consumerTimeout = TimeSpan.FromMinutes(30);

        AccountErasedConsumer.RetryBackoffs.ShouldAllBe(pause => pause < consumerTimeout);
    }

    [Fact]
    public void RetryBackoffs_FromFirstToLast_NeverShrink()
    {
        TimeSpan[] pauses = AccountErasedConsumer.RetryBackoffs;

        pauses.ShouldNotBeEmpty();
        pauses.Zip(pauses.Skip(1)).ShouldAllBe(pair => pair.First <= pair.Second);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"IdentityUserId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"IdentityUserId":"not-a-guid"}""")]
    [InlineData("""{"IdentityUserId":42}""")]
    public void TryDeserialize_WithUnusablePayload_ReturnsNull(string payload)
    {
        // Act
        AccountErased? message = AccountErasedConsumer.TryDeserialize(Encoding.UTF8.GetBytes(payload));

        // Assert
        message.ShouldBeNull();
    }

    [Fact]
    public void TryDeserialize_WithThePayloadTheAuthSystemWrites_ReturnsTheAccountId()
    {
        // Arrange: the outbox writer serializes the shared record with the default options.
        Guid identityUserId = Guid.CreateVersion7();
        string payload = JsonSerializer.Serialize(new AccountErased(identityUserId));

        // Act
        AccountErased? message = AccountErasedConsumer.TryDeserialize(Encoding.UTF8.GetBytes(payload));

        // Assert
        message.ShouldNotBeNull();
        message.IdentityUserId.ShouldBe(identityUserId);
    }

    [Fact]
    public async Task OnDeliveredAsync_WhenTheAckFails_ShouldPutTheDeliveryBackWithAReject()
    {
        // Arrange: the profile is erased, then the channel fails under the ack.
        IChannel channel = Substitute.For<IChannel>();
        channel.BasicAckAsync(DeliveryTag, false, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException(new InvalidOperationException("channel closed")));
        AccountErasedConsumer consumer = CreateConsumer();

        // Act
        await consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None);

        // Assert: a reject, so a message that keeps breaking the consumer ends at the delivery limit.
        await channel.Received(1).BasicRejectAsync(DeliveryTag, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OnDeliveredAsync_WhenTheAckAndTheRejectBothFail_ShouldNotThrow()
    {
        // Arrange: a dead channel. The broker puts the delivery back when the channel closes.
        IChannel channel = Substitute.For<IChannel>();
        channel.BasicAckAsync(DeliveryTag, false, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException(new InvalidOperationException("channel closed")));
        channel.BasicRejectAsync(DeliveryTag, true, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException(new InvalidOperationException("channel closed")));
        AccountErasedConsumer consumer = CreateConsumer();

        // Act & Assert
        await Should.NotThrowAsync(() => consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None));
    }

    [Fact]
    public async Task OnDeliveredAsync_WhenTheDatabaseIsUnavailable_ShouldReturnTheMessageWithANack()
    {
        // Arrange
        IChannel channel = Substitute.For<IChannel>();
        AccountErasedConsumer consumer = CreateConsumer(new StubEraseHandler(() => throw new TimeoutException("database down")));

        // Act
        await consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None);

        // Assert: a nack, which the delivery limit does not count, so an outage never parks an erasure.
        await channel.Received(1).BasicNackAsync(DeliveryTag, false, true, Arg.Any<CancellationToken>());
        await channel.DidNotReceiveWithAnyArgs().BasicRejectAsync(default, default, default);
    }

    [Fact]
    public async Task OnDeliveredAsync_WhenTheErasureFailsForAnotherReason_ShouldReturnTheMessageWithAReject()
    {
        // Arrange: a bug fails the same way every time, so it has to reach the delivery limit and park.
        IChannel channel = Substitute.For<IChannel>();
        AccountErasedConsumer consumer = CreateConsumer(new StubEraseHandler(() => throw new InvalidOperationException("bug")));

        // Act
        await consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None);

        // Assert
        await channel.Received(1).BasicRejectAsync(DeliveryTag, true, Arg.Any<CancellationToken>());
        await channel.DidNotReceiveWithAnyArgs().BasicNackAsync(default, default, default, default);
    }

    [Fact]
    public async Task OnDeliveredAsync_WhenTheCommandIsRefused_ShouldParkTheMessageAtOnce()
    {
        // Arrange: sending a refused command again can never change the answer.
        IChannel channel = Substitute.For<IChannel>();
        AccountErasedConsumer consumer = CreateConsumer(new StubEraseHandler(
            () => Result.Failure(new Error("Translators.Validation", "refused", TypeOfError.Validation))));

        // Act
        await consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None);

        // Assert
        await channel.Received(1).BasicRejectAsync(DeliveryTag, false, Arg.Any<CancellationToken>());
        await channel.DidNotReceiveWithAnyArgs().BasicAckAsync(default, default, default);
    }

    [Fact]
    public async Task OnDeliveredAsync_WhenTheProfileIsErased_ShouldAck()
    {
        // Arrange
        IChannel channel = Substitute.For<IChannel>();
        AccountErasedConsumer consumer = CreateConsumer();

        // Act
        await consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None);

        // Assert
        await channel.Received(1).BasicAckAsync(DeliveryTag, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OnDeliveredAsync_WhenTheDatabaseIsUnavailable_ShouldNackOnlyOnceThePauseRanOut()
    {
        // Arrange
        IChannel channel = Substitute.For<IChannel>();
        await using ServiceProvider services = BuildEraseServices(
            new StubEraseHandler(() => throw new TimeoutException("database down")));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(services, NullLoggerFactory.Instance);

        // Act
        Task delivering = consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None);
        await _clock.WaitForNextTimerAsync();
        _clock.Advance(TimeSpan.FromSeconds(30) - OneMillisecond);
        int wakeUpsJustBeforeThePauseEnds = _clock.WakeUps;
        int channelCallsJustBeforeThePauseEnds = channel.ReceivedCalls().Count();
        _clock.Advance(OneMillisecond);
        await delivering.WaitAsync(WaitLimit);

        // Assert: the channel hears nothing until the pause runs out, and then the message goes back
        wakeUpsJustBeforeThePauseEnds.ShouldBe(0);
        channelCallsJustBeforeThePauseEnds.ShouldBe(0);
        await channel.Received(1).BasicNackAsync(DeliveryTag, false, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OnDeliveredAsync_WhenTheErasureFailsForAnotherReason_ShouldRejectOnlyOnceThePauseRanOut()
    {
        // Arrange
        IChannel channel = Substitute.For<IChannel>();
        await using ServiceProvider services = BuildEraseServices(
            new StubEraseHandler(() => throw new InvalidOperationException("bug")));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(services, NullLoggerFactory.Instance);

        // Act
        Task delivering = consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None);
        await _clock.WaitForNextTimerAsync();
        _clock.Advance(TimeSpan.FromSeconds(30) - OneMillisecond);
        int wakeUpsJustBeforeThePauseEnds = _clock.WakeUps;
        int channelCallsJustBeforeThePauseEnds = channel.ReceivedCalls().Count();
        _clock.Advance(OneMillisecond);
        await delivering.WaitAsync(WaitLimit);

        // Assert: the channel hears nothing until the pause runs out, and then the message goes back
        wakeUpsJustBeforeThePauseEnds.ShouldBe(0);
        channelCallsJustBeforeThePauseEnds.ShouldBe(0);
        await channel.Received(1).BasicRejectAsync(DeliveryTag, true, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnDeliveredAsync_WhenTheHostStopsDuringThePause_ShouldEndWithoutSettlingTheDelivery(
        bool theDatabaseIsUnavailable)
    {
        // Arrange
        using CancellationTokenSource stopping = new();
        IChannel channel = Substitute.For<IChannel>();
        await using ServiceProvider services = BuildEraseServices(
            new StubEraseHandler(() =>
            {
                Exception failure = theDatabaseIsUnavailable
                    ? new TimeoutException("database down")
                    : new InvalidOperationException("bug");
                throw failure;
            }));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(services, NullLoggerFactory.Instance);

        // Act
        Task delivering = consumer.OnDeliveredAsync(channel, Delivery(), stopping.Token);
        await _clock.WaitForNextTimerAsync();
        await stopping.CancelAsync();
        await delivering.WaitAsync(WaitLimit);

        // Assert: no ack, no nack and no reject
        channel.ReceivedCalls().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnDeliveredAsync_WhenTheHostStopsDuringThePause_ShouldLogNothingMore(
        bool theDatabaseIsUnavailable)
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        using CancellationTokenSource stopping = new();
        IChannel channel = Substitute.For<IChannel>();
        await using ServiceProvider services = BuildEraseServices(
            new StubEraseHandler(() =>
            {
                Exception failure = theDatabaseIsUnavailable
                    ? new TimeoutException("database down")
                    : new InvalidOperationException("bug");
                throw failure;
            }));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(services, loggerFactory);

        // Act
        Task delivering = consumer.OnDeliveredAsync(channel, Delivery(), stopping.Token);
        await _clock.WaitForNextTimerAsync();
        int logEntriesBeforeTheStop = loggerFactory.Entries.Count;
        await stopping.CancelAsync();
        await delivering.WaitAsync(WaitLimit);

        // Assert
        loggerFactory.Entries.Count.ShouldBe(logEntriesBeforeTheStop);
    }

    /// <summary>
    /// The sixth outage in a row proves the ceiling: after the last pause the pace stays the same.
    /// </summary>
    [Fact]
    public async Task OnDeliveredAsync_WhileTheDatabaseStaysUnavailable_ShouldWaitLongerBeforeEachNackUpToTheLastPause()
    {
        // Arrange
        IChannel channel = Substitute.For<IChannel>();
        await using ServiceProvider services = BuildEraseServices(
            new StubEraseHandler(() => throw new TimeoutException("database down")));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(services, NullLoggerFactory.Instance);

        // Act
        IReadOnlyList<int> wakeUpsJustBeforeEachPauseEnds =
            await DeliverThroughPausesAsync(consumer, channel, PausesUpToTheLastAndOnceMore);

        // Assert: no pause ended early, and each delivery finished once its pause ran out
        wakeUpsJustBeforeEachPauseEnds.ShouldBe([0, 1, 2, 3, 4, 5]);
    }

    [Fact]
    public async Task OnDeliveredAsync_AfterAnErasureSucceeds_ShouldStartThePausesOverFromTheFirst()
    {
        // Arrange
        int attempts = 0;
        IChannel channel = Substitute.For<IChannel>();
        await using ServiceProvider services = BuildEraseServices(
            new StubEraseHandler(() => ++attempts == 3 ? Result.Success() : throw new TimeoutException("database down")));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(services, NullLoggerFactory.Instance);

        // Act
        await DeliverThroughPausesAsync(consumer, channel, [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)]);
        await consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None).WaitAsync(WaitLimit);
        IReadOnlyList<int> wakeUpsJustBeforeTheNextPauseEnds =
            await DeliverThroughPausesAsync(consumer, channel, [TimeSpan.FromSeconds(30)]);

        // Assert
        wakeUpsJustBeforeTheNextPauseEnds.ShouldBe([2]);
    }

    /// <summary>
    /// The level tells an operator when to look: by the last pause the outage is long enough for a person.
    /// </summary>
    [Fact]
    public async Task OnDeliveredAsync_WhileTheDatabaseStaysUnavailable_ShouldLogAnErrorOnlyFromTheLastPauseOn()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        IChannel channel = Substitute.For<IChannel>();
        await using ServiceProvider services = BuildEraseServices(
            new StubEraseHandler(() => throw new TimeoutException("database down")));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(services, loggerFactory);

        // Act
        await DeliverThroughPausesAsync(consumer, channel, PausesUpToTheLastAndOnceMore);

        // Assert
        loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.AccountConsumerEraseFailed)
            .Select(entry => entry.Level)
            .ShouldBe([LogLevel.Warning, LogLevel.Warning, LogLevel.Warning, LogLevel.Warning, LogLevel.Error, LogLevel.Error]);
    }

    /// <summary>
    /// A bug tells nothing about the database, so earlier outages do not lengthen its pause.
    /// </summary>
    [Fact]
    public async Task OnDeliveredAsync_AfterAnErrorThatIsNotAnOutage_ShouldRequeueOnlyOnceTheFirstPauseRanOut()
    {
        // Arrange
        int attempts = 0;
        IChannel channel = Substitute.For<IChannel>();
        await using ServiceProvider services = BuildEraseServices(
            new StubEraseHandler(() =>
            {
                Exception failure = ++attempts <= 2
                    ? new TimeoutException("database down")
                    : new InvalidOperationException("bug");
                throw failure;
            }));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(services, NullLoggerFactory.Instance);

        // Act
        IReadOnlyList<int> wakeUpsJustBeforeEachPauseEnds = await DeliverThroughPausesAsync(
            consumer,
            channel,
            [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(30)]);

        // Assert
        wakeUpsJustBeforeEachPauseEnds.ShouldBe([0, 1, 2]);
    }

    public static TheoryData<Exception> DatabaseOutages() => new()
    {
        new TimeoutException("timed out"),
        new System.Net.Sockets.SocketException(),
        new Npgsql.NpgsqlException("connection lost", new TimeoutException()),
        new Npgsql.PostgresException("password authentication failed", "FATAL", "FATAL", "28P01"),
        new Npgsql.PostgresException("permission denied for table Translators", "ERROR", "ERROR", "42501"),
        new Npgsql.PostgresException("relation does not exist", "ERROR", "ERROR", "42P01"),
        new Microsoft.EntityFrameworkCore.DbUpdateException("save failed", new Npgsql.PostgresException("internal error", "ERROR", "ERROR", "XX000")),
        new Microsoft.EntityFrameworkCore.Storage.RetryLimitExceededException("retries spent", new InvalidOperationException()),
        new Microsoft.EntityFrameworkCore.DbUpdateException("save failed", new TimeoutException())
    };

    [Theory]
    [MemberData(nameof(DatabaseOutages))]
    public void IsDatabaseUnavailable_ForAnOutage_ReturnsTrue(Exception exception)
    {
        AccountErasedConsumer.IsDatabaseUnavailable(exception).ShouldBeTrue();
    }

    public static TheoryData<Exception> OtherFailures() => new()
    {
        new InvalidOperationException("bug"),
        new ArgumentException("bad argument"),
        new Microsoft.EntityFrameworkCore.DbUpdateException("lost update", new InvalidOperationException()),
        new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("another write changed the row")
    };

    [Theory]
    [MemberData(nameof(OtherFailures))]
    public void IsDatabaseUnavailable_ForAnotherFailure_ReturnsFalse(Exception exception)
    {
        AccountErasedConsumer.IsDatabaseUnavailable(exception).ShouldBeFalse();
    }

    [Fact]
    public void BuildConnectionFactory_FromTheSettings_ConnectsWhereTheyPoint()
    {
        // Arrange: no value is the client's default, so a setting the factory drops shows up.
        RabbitMqSettings settings = new()
        {
            Host = "broker.internal",
            Port = 5673,
            Username = "tms-consumer",
            Password = "a-broker-password",
            VirtualHost = "/lotro"
        };

        // Act
        ConnectionFactory connectionFactory = AccountErasedConsumer.BuildConnectionFactory(settings);

        // Assert
        connectionFactory.HostName.ShouldBe("broker.internal");
        connectionFactory.Port.ShouldBe(5673);
        connectionFactory.UserName.ShouldBe("tms-consumer");
        connectionFactory.Password.ShouldBe("a-broker-password");
        connectionFactory.VirtualHost.ShouldBe("/lotro");
    }

    [Fact]
    public void BuildConnectionFactory_FromTheSettings_TurnsOnAutomaticAndTopologyRecovery()
    {
        // Arrange: the watch leaves a single closed look to automatic recovery, so recovery must be on.
        RabbitMqSettings settings = new()
        {
            Host = "broker",
            Username = "rabbitmq",
            Password = "a-broker-password"
        };

        // Act
        ConnectionFactory connectionFactory = AccountErasedConsumer.BuildConnectionFactory(settings);

        // Assert
        connectionFactory.AutomaticRecoveryEnabled.ShouldBeTrue();
        connectionFactory.TopologyRecoveryEnabled.ShouldBeTrue();
    }

    public static TheoryData<TimeSpan[], TimeSpan[], TimeSpan> UnusableTimings() => new()
    {
        { [], [TimeSpan.Zero], TimeSpan.FromSeconds(1) },
        { [TimeSpan.Zero, TimeSpan.FromSeconds(-1)], [TimeSpan.Zero], TimeSpan.FromSeconds(1) },
        { [TimeSpan.Zero], [], TimeSpan.FromSeconds(1) },
        { [TimeSpan.Zero], [TimeSpan.FromSeconds(-1), TimeSpan.Zero], TimeSpan.FromSeconds(1) },
        { [TimeSpan.Zero], [TimeSpan.Zero], TimeSpan.Zero },
        { [TimeSpan.Zero], [TimeSpan.Zero], TimeSpan.FromSeconds(-1) }
    };

    [Theory]
    [MemberData(nameof(UnusableTimings))]
    public void Constructor_WithAnUnusableTiming_ShouldThrow(
        TimeSpan[] connectBackoffs,
        TimeSpan[] retryBackoffs,
        TimeSpan watchInterval)
    {
        // Act & Assert: a pause or a watch the consumer cannot wait out would only fail later, in a loop.
        Should.Throw<ArgumentOutOfRangeException>(() => new AccountErasedConsumer(
            Substitute.For<IConnectionFactory>(),
            Substitute.For<IServiceScopeFactory>(),
            _status,
            TimeProvider.System,
            NullLogger<AccountErasedConsumer>.Instance,
            connectBackoffs,
            retryBackoffs,
            watchInterval));
    }

    public static TheoryData<Exception> AttachFailures() => new()
    {
        new TaskCanceledException("The client timed out on its own."),
        new OperationCanceledException("The client gave up on a step."),
        new BrokerUnreachableException(new IOException("Connection refused"))
    };

    [Theory]
    [MemberData(nameof(AttachFailures))]
    public async Task ExecuteAsync_WhenAnAttachFailsWhileTheHostRuns_ShouldAttachAgain(Exception failure)
    {
        // Arrange: the first connect fails while the host runs. A cancellation is how the client
        // reports its own timeout, so only the host's stop token may end the consumer.
        BrokerStub broker = new(true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IConnection>(failure), Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMinutes(1));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        bool attached = await broker.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert
        attached.ShouldBeTrue();
    }

    /// <summary>
    /// On a new broker the TMS can start before the AuthSystem has declared the exchange (ADR-0065). The
    /// integration tests declare it before their host starts, so only this test has that order (#1856).
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenTheAccountExchangeIsNotThereYet_ShouldAttachAgain()
    {
        // Arrange
        BrokerStub withoutTheExchange = BrokerStub.WithoutTheAccountExchange();
        BrokerStub broker = new(true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(withoutTheExchange.Connection), Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMinutes(1));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        bool attached = await broker.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert
        attached.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheAttachFailsMoreTimesThanThereArePauses_ShouldKeepRetrying()
    {
        // Arrange: four failed connects against two pauses, so the consumer must not run past the list.
        BrokerStub broker = new(true);
        Exception failure = new BrokerUnreachableException(new IOException("Connection refused"));
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(
                Task.FromException<IConnection>(failure),
                Task.FromException<IConnection>(failure),
                Task.FromException<IConnection>(failure),
                Task.FromException<IConnection>(failure),
                Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = new(
            connectionFactory,
            Substitute.For<IServiceScopeFactory>(),
            _status,
            TimeProvider.System,
            NullLogger<AccountErasedConsumer>.Instance,
            [TimeSpan.Zero, TimeSpan.Zero],
            [TimeSpan.Zero],
            TimeSpan.FromMinutes(1));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        bool attached = await broker.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert
        attached.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WhileTheBrokerStaysDown_ShouldWaitLongerBeforeEachAttemptUpToTheLastPause()
    {
        // Arrange
        TimeSpan[] expectedPauses =
        [
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(15),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1)
        ];
        BrokerStub broker = new(true);
        Exception failure = new BrokerUnreachableException(new IOException("Connection refused"));
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(
                Task.FromException<IConnection>(failure),
                Task.FromException<IConnection>(failure),
                Task.FromException<IConnection>(failure),
                Task.FromException<IConnection>(failure),
                Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, TimeSpan.FromMinutes(1));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        IReadOnlyList<int> wakeUpsJustBeforeEachPauseEnds = await WaitThroughAsync(expectedPauses);
        bool attached = await broker.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert: no pause ended early, and the attempt after the last pause attached
        wakeUpsJustBeforeEachPauseEnds.ShouldBe([0, 1, 2, 3]);
        attached.ShouldBeTrue();
    }

    /// <summary>
    /// One closed look is left to automatic recovery; the second in a row attaches again.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenTheChannelStaysClosed_ShouldAttachAgainOnlyAfterTwoWatchIntervals()
    {
        // Arrange
        TimeSpan watchInterval = TimeSpan.FromSeconds(30);
        BrokerStub closedChannel = new(false);
        BrokerStub openChannel = new(true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(closedChannel.Connection), Task.FromResult(openChannel.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act: the second look's timer starts only after the first look and any attach it made, so
        // the connection count read there is final.
        await consumer.StartAsync(CancellationToken.None);
        await _clock.WaitForNextTimerAsync();
        _clock.Advance(watchInterval - OneMillisecond);
        int wakeUpsJustBeforeTheFirstLook = _clock.WakeUps;
        _clock.Advance(OneMillisecond);
        await _clock.WaitForNextTimerAsync();
        int connectionsAfterTheFirstLook = connectionFactory.ReceivedCalls().Count();
        _clock.Advance(watchInterval);
        bool attachedAgain = await openChannel.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert: no look came early, the first closed look kept the old connection, and the second
        // attached again
        wakeUpsJustBeforeTheFirstLook.ShouldBe(0);
        connectionsAfterTheFirstLook.ShouldBe(1);
        attachedAgain.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WhenAnAttachFailsAfterTheConnect_ShouldDisposeThatConnectionBeforeTheNextAttempt()
    {
        // Arrange: the connection opens, the channel does not. Left alive, automatic recovery would keep
        // it open for good.
        BrokerStub refusedChannel = BrokerStub.RefusingTheChannel();
        BrokerStub openChannel = new(true);
        bool disposedBeforeTheNextAttempt = false;
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(
                _ => Task.FromResult(refusedChannel.Connection),
                _ =>
                {
                    disposedBeforeTheNextAttempt = refusedChannel.IsConnectionDisposed;
                    return Task.FromResult(openChannel.Connection);
                });
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMinutes(1));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        bool attached = await openChannel.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert
        attached.ShouldBeTrue();
        disposedBeforeTheNextAttempt.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheHostStopsDuringTheAttach_ShouldEndWithoutAnError()
    {
        // Arrange: a broker that never answers, so the connect waits until the host stops it.
        TaskCompletionSource connecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IConnection> neverAnswers = new();
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                connecting.TrySetResult();
                return neverAnswers.Task.WaitAsync(callInfo.Arg<CancellationToken>());
            });
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMinutes(1));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        await connecting.Task.WaitAsync(WaitLimit);
        await StopWithinLimitAsync(consumer);

        // Assert
        Task execution = consumer.ExecuteTask.ShouldNotBeNull();
        execution.IsCompletedSuccessfully.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_AfterTheBrokerClosedTheChannel_ShouldAttachAgain()
    {
        // Arrange: the broker closes the first channel after the consumer attached, as it does after an
        // ack for a delivery it no longer knows. Automatic recovery does not bring such a channel back.
        BrokerStub closedChannel = new(false);
        BrokerStub openChannel = new(true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(closedChannel.Connection), Task.FromResult(openChannel.Connection));
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMilliseconds(10));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        bool attachedAgain = await openChannel.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert
        attachedAgain.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_AfterTheBrokerCancelledTheSubscription_ShouldAttachAgain()
    {
        // Arrange: the channel stays open, but the broker cancels the subscription, as it does when the
        // queue is deleted to change its arguments. Automatic recovery does not bring that back.
        BrokerStub cancelledSubscription = new(true);
        BrokerStub newSubscription = new(true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(cancelledSubscription.Connection), Task.FromResult(newSubscription.Connection));
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMilliseconds(10));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        await cancelledSubscription.WaitUntilConsumingAsync();
        await cancelledSubscription.CancelSubscriptionAsync();
        bool attachedAgain = await newSubscription.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert
        attachedAgain.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_BeforeItAttachesAgain_ShouldDisposeTheOldConnection()
    {
        // Arrange: a detached consumer whose old connection stayed alive would come back through
        // automatic recovery and consume next to the new one.
        BrokerStub closedChannel = new(false);
        BrokerStub openChannel = new(true);
        bool disposedBeforeTheNextAttempt = false;
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(
                _ => Task.FromResult(closedChannel.Connection),
                _ =>
                {
                    disposedBeforeTheNextAttempt = closedChannel.IsConnectionDisposed;
                    return Task.FromResult(openChannel.Connection);
                });
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMilliseconds(10));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        bool attachedAgain = await openChannel.WaitUntilConsumingAsync();
        await StopWithinLimitAsync(consumer);

        // Assert
        attachedAgain.ShouldBeTrue();
        disposedBeforeTheNextAttempt.ShouldBeTrue();
    }

    [Theory]
    [InlineData(new[] { true })]
    [InlineData(new[] { false, true })]
    [InlineData(new[] { false, true, false, true })]
    public async Task ExecuteAsync_WhenTheChannelIsNeverClosedTwoLooksInARow_ShouldNotConnectAgain(bool[] channelOpenOnLooks)
    {
        // Arrange: closed on single looks at most, as after a short loss automatic recovery fixes. The
        // last answer holds for every later look, every 10 ms.
        BrokerStub broker = new(channelOpenOnLooks);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMilliseconds(10));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        bool lookedThirtyTimes = await broker.WaitForLooksAsync(30);
        await StopWithinLimitAsync(consumer);

        // Assert: a new connection is a side effect the consumer returns nothing about
        lookedThirtyTimes.ShouldBeTrue();
        await connectionFactory.Received(1).CreateConnectionAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheChannelIsClosedExactlyTwoLooksInARow_ShouldConnectAgainOnce()
    {
        // Arrange: open again on every look after the second, every 10 ms.
        BrokerStub broker = new(false, false, true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumer(connectionFactory, TimeSpan.FromMilliseconds(10));

        // Act
        await consumer.StartAsync(CancellationToken.None);
        bool lookedThirtyTimes = await broker.WaitForLooksAsync(30);
        await StopWithinLimitAsync(consumer);

        // Assert: a new connection is a side effect the consumer returns nothing about
        lookedThirtyTimes.ShouldBeTrue();
        await connectionFactory.Received(2).CreateConnectionAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// A detached consumer says so from its first closed look, and a new attach counts only once a look
    /// confirms it: a broker that drops every subscription at once must not read as attached.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenTheChannelStaysClosed_ShouldReportDetachedUntilALookFindsItAttachedAgain()
    {
        // Arrange
        BrokerStub closedChannel = new(true, false);
        BrokerStub openChannel = new(true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(closedChannel.Connection), Task.FromResult(openChannel.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act: two attaches with three looks between them, then the first look of the second attach
        IReadOnlyList<long> attached = await ReadAttachedAfterTheAttachAndEachLookAsync(consumer, looks: 4);
        await StopWithinLimitAsync(consumer);

        // Assert
        attached.ShouldBe([0, 1, 0, 0, 1]);
    }

    [Fact]
    public async Task ExecuteAsync_OnEveryOpenLook_ShouldReportHowManyMessagesAreParked()
    {
        // Arrange
        BrokerStub broker = new(true);
        IChannel countChannel = CountChannel(() => 2u, () => 0u, () => 5u);
        broker.OpenAfterTheConsumerChannel(countChannel);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act
        IReadOnlyList<long?> parkedMessages = await ReadParkedMessagesAfterEachOfThreeLooksAsync(consumer);
        await StopWithinLimitAsync(consumer);

        // Assert
        parkedMessages.ShouldBe([2, 0, 5]);
    }

    /// <summary>
    /// A closed channel says nothing about the parking queue, so the last count stands.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_OnAClosedLook_ShouldKeepTheLastCount()
    {
        // Arrange
        BrokerStub broker = new(true, false, true);
        IChannel countChannel = CountChannel(() => 2u, () => 5u);
        broker.OpenAfterTheConsumerChannel(countChannel);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act
        IReadOnlyList<long?> parkedMessages = await ReadParkedMessagesAfterEachOfThreeLooksAsync(consumer);
        await StopWithinLimitAsync(consumer);

        // Assert
        parkedMessages.ShouldBe([2, 2, 5]);
    }

    /// <summary>
    /// Automatic recovery brings the channel back with no new attach, so only the look can end the alert.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenTheChannelComesBackByItself_ShouldReportAttachedAgain()
    {
        // Arrange
        BrokerStub broker = new(true, false, true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act
        IReadOnlyList<long> attached = await ReadAttachedAfterTheAttachAndEachLookAsync(consumer, looks: 3);
        await StopWithinLimitAsync(consumer);

        // Assert
        attached.ShouldBe([0, 1, 0, 1]);
    }

    /// <summary>
    /// A broker that is down from the start is the main case the detached alert exists for.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhileTheFirstAttachKeepsFailing_ShouldReportDetachedUntilItAttaches()
    {
        // Arrange
        BrokerStub broker = new(true);
        Exception failure = new BrokerUnreachableException(new IOException("Connection refused"));
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(
                Task.FromException<IConnection>(failure),
                Task.FromException<IConnection>(failure),
                Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act: each wait ends when the next pause or watch timer starts, so each read is final
        await consumer.StartAsync(CancellationToken.None);
        await _clock.WaitForNextTimerAsync();
        long duringTheFirstPause = ReadAttachedGauge();
        _clock.Advance(AccountErasedConsumer.ConnectBackoffs[0]);
        await _clock.WaitForNextTimerAsync();
        long duringTheSecondPause = ReadAttachedGauge();
        _clock.Advance(AccountErasedConsumer.ConnectBackoffs[1]);
        await _clock.WaitForNextTimerAsync();
        _clock.Advance(AccountErasedConsumer.WatchInterval);
        await _clock.WaitForNextTimerAsync();
        long afterTheFirstLook = ReadAttachedGauge();
        await StopWithinLimitAsync(consumer);

        // Assert
        new[] { duringTheFirstPause, duringTheSecondPause, afterTheFirstLook }.ShouldBe([0, 0, 1]);
    }

    [Fact]
    public async Task ExecuteAsync_WhileTheAttachAfterALostQueueKeepsFailing_ShouldReportDetachedUntilItAttaches()
    {
        // Arrange
        BrokerStub closedChannel = new(true, false);
        BrokerStub openChannel = new(true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult(closedChannel.Connection),
                Task.FromException<IConnection>(new BrokerUnreachableException(new IOException("Connection refused"))),
                Task.FromResult(openChannel.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act: one open look, two closed looks, then a failed attach, whose pause ends the last wait
        IReadOnlyList<long> untilTheAttachFails = await ReadAttachedAfterTheAttachAndEachLookAsync(consumer, looks: 3);
        _clock.Advance(AccountErasedConsumer.ConnectBackoffs[0]);
        await _clock.WaitForNextTimerAsync();
        _clock.Advance(AccountErasedConsumer.WatchInterval);
        await _clock.WaitForNextTimerAsync();
        long onTheFirstLookAfterTheSecondAttach = ReadAttachedGauge();
        await StopWithinLimitAsync(consumer);

        // Assert
        untilTheAttachFails.ShouldBe([0, 1, 0, 0]);
        onTheFirstLookAfterTheSecondAttach.ShouldBe(1);
    }

    /// <summary>
    /// A deleted queue cancels the subscription and leaves the channel open, so the channel alone says nothing.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenTheBrokerCancelsTheSubscriptionOnAnOpenChannel_ShouldReportDetached()
    {
        // Arrange
        BrokerStub cancelledSubscription = new(true);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult(cancelledSubscription.Connection),
                Task.FromException<IConnection>(new BrokerUnreachableException(new IOException("Connection refused"))));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act: two looks at the cancelled subscription, then a failed attach, whose pause ends the third wait
        IReadOnlyList<long> beforeTheCancel = await ReadAttachedAfterTheAttachAndEachLookAsync(consumer, looks: 1);
        await cancelledSubscription.CancelSubscriptionAsync();
        _clock.Advance(AccountErasedConsumer.WatchInterval);
        await _clock.WaitForNextTimerAsync();
        long afterTheCancel = ReadAttachedGauge();
        _clock.Advance(AccountErasedConsumer.WatchInterval);
        await _clock.WaitForNextTimerAsync();
        long whileTheAttachFails = ReadAttachedGauge();
        await StopWithinLimitAsync(consumer);

        // Assert
        beforeTheCancel.ShouldBe([0, 1]);
        new[] { afterTheCancel, whileTheAttachFails }.ShouldBe([0, 0]);
    }

    public static TheoryData<Exception> CountFailures() => new()
    {
        new TaskCanceledException("The client timed out on its own."),
        new OperationCanceledException("The client gave up on a step."),
        new OperationInterruptedException(new ShutdownEventArgs(ShutdownInitiator.Peer, 404, "NOT_FOUND - no queue"))
    };

    /// <summary>
    /// An exception that leaves the consumer stops the whole API, and the client reports its own timeout as
    /// a cancellation (#1087).
    /// </summary>
    [Theory]
    [MemberData(nameof(CountFailures))]
    public async Task ExecuteAsync_WhenACountFailsWhileTheHostRuns_ShouldKeepTheLastCountAndCountAgain(Exception failure)
    {
        // Arrange
        BrokerStub broker = new(true);
        IChannel countChannel = CountChannel(() => 2u, () => throw failure, () => 5u);
        broker.OpenAfterTheConsumerChannel(countChannel);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act
        IReadOnlyList<long?> parkedMessages = await ReadParkedMessagesAfterEachOfThreeLooksAsync(consumer);
        long attached = ReadAttachedGauge();
        await StopWithinLimitAsync(consumer);

        // Assert
        parkedMessages.ShouldBe([2, 2, 5]);
        attached.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheChannelForACountDoesNotOpen_ShouldReportNoCountAndStayAttached()
    {
        // Arrange
        BrokerStub broker = new(true);
        broker.RefuseEveryChannelAfterTheConsumerChannel();
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act
        IReadOnlyList<long?> parkedMessages = await ReadParkedMessagesAfterEachOfThreeLooksAsync(consumer);
        long attached = ReadAttachedGauge();
        await StopWithinLimitAsync(consumer);

        // Assert
        parkedMessages.ShouldBe([null, null, null]);
        attached.ShouldBe(1);
    }

    /// <summary>
    /// While the counts fail, the parked message alert reads an old number, so somebody should look.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenACountFailsWhileTheHostRuns_ShouldLogAWarning()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        BrokerStub broker = new(true);
        IChannel countChannel = CountChannel(() => throw new TaskCanceledException("The client timed out on its own."), () => 0u);
        broker.OpenAfterTheConsumerChannel(countChannel);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(
            connectionFactory, AccountErasedConsumer.WatchInterval, loggerFactory);

        // Act
        await ReadParkedMessagesAfterEachOfThreeLooksAsync(consumer);
        await StopWithinLimitAsync(consumer);

        // Assert
        loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.AccountConsumerQueueCheckFailed)
            .Select(entry => entry.Level)
            .ShouldBe([LogLevel.Warning]);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheHostStopsDuringACount_ShouldEndWithoutAnErrorOrAWarning()
    {
        // Arrange: a broker that never answers the count
        using CapturingLoggerFactory loggerFactory = new();
        TaskCompletionSource counting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<QueueDeclareOk> neverAnswers = new();
        BrokerStub broker = new(true);
        IChannel countChannel = Substitute.For<IChannel>();
        AnswerQueueDeclare(countChannel, callInfo =>
        {
            counting.TrySetResult();
            return neverAnswers.Task.WaitAsync(callInfo.Arg<CancellationToken>());
        });
        broker.OpenAfterTheConsumerChannel(countChannel);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(
            connectionFactory, AccountErasedConsumer.WatchInterval, loggerFactory);

        // Act
        await consumer.StartAsync(CancellationToken.None);
        await _clock.WaitForNextTimerAsync();
        _clock.Advance(AccountErasedConsumer.WatchInterval);
        await counting.Task.WaitAsync(WaitLimit);
        await StopWithinLimitAsync(consumer);

        // Assert
        Task execution = consumer.ExecuteTask.ShouldNotBeNull();
        execution.IsCompletedSuccessfully.ShouldBeTrue();
        loggerFactory.Entries.ShouldAllBe(entry => entry.Level < LogLevel.Warning);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheHostStopsWhileTheChannelForACountOpens_ShouldEndWithoutAnErrorOrAWarning()
    {
        // Arrange: a broker that opens the consumer's channel and never answers the next one
        using CapturingLoggerFactory loggerFactory = new();
        TaskCompletionSource opening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IChannel> neverOpens = new();
        BrokerStub broker = new(true);
        IChannel consumerChannel = await broker.Connection.CreateChannelAsync();
        int channels = 0;
        broker.Connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                if (Interlocked.Increment(ref channels) == 1)
                {
                    return Task.FromResult(consumerChannel);
                }

                opening.TrySetResult();
                return neverOpens.Task.WaitAsync(callInfo.Arg<CancellationToken>());
            });
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(
            connectionFactory, AccountErasedConsumer.WatchInterval, loggerFactory);

        // Act
        await consumer.StartAsync(CancellationToken.None);
        await _clock.WaitForNextTimerAsync();
        _clock.Advance(AccountErasedConsumer.WatchInterval);
        await opening.Task.WaitAsync(WaitLimit);
        await StopWithinLimitAsync(consumer);

        // Assert
        Task execution = consumer.ExecuteTask.ShouldNotBeNull();
        execution.IsCompletedSuccessfully.ShouldBeTrue();
        loggerFactory.Entries.ShouldAllBe(entry => entry.Level < LogLevel.Warning);
    }

    [Fact]
    public async Task ExecuteAsync_AfterACount_ShouldCloseTheChannelItCountedOn()
    {
        // Arrange
        BrokerStub broker = new(true);
        IChannel countChannel = CountChannel(() => 0u);
        broker.OpenAfterTheConsumerChannel(countChannel);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act
        await ReadParkedMessagesAfterEachOfThreeLooksAsync(consumer);
        await StopWithinLimitAsync(consumer);

        // Assert: resource cleanup, which the consumer returns nothing about; an open channel per look would
        // pile up at the broker
        await countChannel.Received(3).DisposeAsync();
    }

    /// <summary>
    /// A client timeout leaves the channel open at the broker, so a count that fails must close it too.
    /// </summary>
    [Theory]
    [MemberData(nameof(CountFailures))]
    public async Task ExecuteAsync_WhenACountFails_ShouldStillCloseTheChannelItCountedOn(Exception failure)
    {
        // Arrange
        BrokerStub broker = new(true);
        IChannel countChannel = CountChannel(() => throw failure);
        broker.OpenAfterTheConsumerChannel(countChannel);
        IConnectionFactory connectionFactory = Substitute.For<IConnectionFactory>();
        connectionFactory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(broker.Connection));
        using AccountErasedConsumer consumer = CreateConsumerOnTheFakeClock(connectionFactory, AccountErasedConsumer.WatchInterval);

        // Act
        await ReadParkedMessagesAfterEachOfThreeLooksAsync(consumer);
        await StopWithinLimitAsync(consumer);

        // Assert: resource cleanup, which the consumer returns nothing about
        await countChannel.Received(3).DisposeAsync();
    }

    public AccountErasedConsumerTests()
    {
        _status = new AccountConsumerStatus(_meterFactory);
    }

    private AccountErasedConsumer CreateConsumer(StubEraseHandler? handler = null)
    {
        StubEraseHandler eraseHandler = handler ?? new StubEraseHandler(Result.Success);
        ServiceProvider services = new ServiceCollection()
            .AddScoped<ICommandHandler<EraseTranslatorProfile.Command, Result>>(_ => eraseHandler)
            .BuildServiceProvider();

        return new AccountErasedConsumer(
            Substitute.For<IConnectionFactory>(),
            services.GetRequiredService<IServiceScopeFactory>(),
            _status,
            TimeProvider.System,
            NullLogger<AccountErasedConsumer>.Instance,
            [TimeSpan.Zero],
            [TimeSpan.Zero],
            TimeSpan.FromMinutes(1));
    }

    private AccountErasedConsumer CreateConsumer(IConnectionFactory connectionFactory, TimeSpan watchInterval) =>
        new(
            connectionFactory,
            Substitute.For<IServiceScopeFactory>(),
            _status,
            TimeProvider.System,
            NullLogger<AccountErasedConsumer>.Instance,
            [TimeSpan.Zero],
            [TimeSpan.Zero],
            watchInterval);

    /// <summary>
    /// Built the way the container builds it, so the pauses are the ones production uses. No delivery
    /// path touches the broker connection.
    /// </summary>
    private AccountErasedConsumer CreateConsumerOnTheFakeClock(IServiceProvider services, ILoggerFactory loggerFactory) =>
        new(
            new OptionsWrapper<RabbitMqSettings>(new RabbitMqSettings
            {
                Host = "account-erased-consumer-tests.invalid",
                Username = "tms-consumer",
                Password = "a-broker-password"
            }),
            services.GetRequiredService<IServiceScopeFactory>(),
            _status,
            _clock,
            new Logger<AccountErasedConsumer>(loggerFactory));

    private static ServiceProvider BuildEraseServices(StubEraseHandler handler) =>
        new ServiceCollection()
            .AddScoped<ICommandHandler<EraseTranslatorProfile.Command, Result>>(_ => handler)
            .BuildServiceProvider();

    private AccountErasedConsumer CreateConsumerOnTheFakeClock(
        IConnectionFactory connectionFactory,
        TimeSpan watchInterval,
        ILoggerFactory? loggerFactory = null) =>
        new(
            connectionFactory,
            Substitute.For<IServiceScopeFactory>(),
            _status,
            _clock,
            new Logger<AccountErasedConsumer>(loggerFactory ?? NullLoggerFactory.Instance),
            AccountErasedConsumer.ConnectBackoffs,
            [TimeSpan.Zero],
            watchInterval);

    /// <summary>
    /// Returns how many pauses had ended a millisecond before each was due. A pause that is too long
    /// never lets its delivery finish, so the wait fails the test.
    /// </summary>
    private async Task<IReadOnlyList<int>> DeliverThroughPausesAsync(
        AccountErasedConsumer consumer,
        IChannel channel,
        IEnumerable<TimeSpan> pauses)
    {
        List<int> wakeUpsJustBeforeEachPauseEnds = [];

        foreach (TimeSpan pause in pauses)
        {
            Task delivering = consumer.OnDeliveredAsync(channel, Delivery(), CancellationToken.None);
            await _clock.WaitForNextTimerAsync();
            _clock.Advance(pause - OneMillisecond);
            wakeUpsJustBeforeEachPauseEnds.Add(_clock.WakeUps);
            _clock.Advance(OneMillisecond);
            await delivering.WaitAsync(WaitLimit);
        }

        return wakeUpsJustBeforeEachPauseEnds;
    }

    /// <summary>
    /// Returns how many had ended a millisecond before each was due. One that is too long never starts
    /// the next, so <see cref="TimerWatchingTimeProvider.WaitForNextTimerAsync"/> fails the test.
    /// </summary>
    private async Task<IReadOnlyList<int>> WaitThroughAsync(IEnumerable<TimeSpan> pauses)
    {
        List<int> wakeUpsJustBeforeEachPauseEnds = [];

        foreach (TimeSpan pause in pauses)
        {
            await _clock.WaitForNextTimerAsync();
            _clock.Advance(pause - OneMillisecond);
            wakeUpsJustBeforeEachPauseEnds.Add(_clock.WakeUps);
            _clock.Advance(OneMillisecond);
        }

        return wakeUpsJustBeforeEachPauseEnds;
    }

    /// <summary>
    /// Never waits longer than <see cref="WaitLimit"/>, so a consumer that ignores its stop token never
    /// hangs the run. It returns quietly at the limit; a test about stopping checks the outcome itself.
    /// </summary>
    private static async Task StopWithinLimitAsync(AccountErasedConsumer consumer)
    {
        using CancellationTokenSource stopLimit = new(WaitLimit);
        await consumer.StopAsync(stopLimit.Token);
    }

    /// <summary>
    /// One answer per count; the last answer holds for every later count.
    /// </summary>
    private static IChannel CountChannel(params Func<uint>[] answers)
    {
        int counts = 0;
        IChannel channel = Substitute.For<IChannel>();
        AnswerQueueDeclare(channel, callInfo => Task.FromResult(callInfo.ArgAt<string>(0) == AccountEventsTopology.ErasedDeadLetterQueue
            ? new QueueDeclareOk(AccountEventsTopology.ErasedDeadLetterQueue, answers[Math.Min(counts++, answers.Length - 1)](), consumerCount: 0)
            : new QueueDeclareOk(callInfo.ArgAt<string>(0), messageCount: 99, consumerCount: 1)));
        return channel;
    }

    private static void AnswerQueueDeclare(IChannel channel, Func<CallInfo, Task<QueueDeclareOk>> answer) =>
        channel.QueueDeclareAsync(
                Arg.Any<string>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IDictionary<string, object?>?>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(answer);

    /// <summary>
    /// The next watch timer starts only after a look and its count are done, so each read is final.
    /// <c>null</c> means that the gauge reported nothing.
    /// </summary>
    private async Task<IReadOnlyList<long?>> ReadParkedMessagesAfterEachOfThreeLooksAsync(AccountErasedConsumer consumer)
    {
        List<long?> parkedMessages = [];

        await consumer.StartAsync(CancellationToken.None);
        await _clock.WaitForNextTimerAsync();

        for (int look = 0; look < 3; look++)
        {
            _clock.Advance(AccountErasedConsumer.WatchInterval);
            await _clock.WaitForNextTimerAsync();
            parkedMessages.Add(ReadParkedMessagesGauge());
        }

        return parkedMessages;
    }

    /// <summary>
    /// One value right after the attach and one after each look. The next timer starts only after a look, and
    /// after any attach it led to, so each read is final.
    /// </summary>
    private async Task<IReadOnlyList<long>> ReadAttachedAfterTheAttachAndEachLookAsync(AccountErasedConsumer consumer, int looks)
    {
        await consumer.StartAsync(CancellationToken.None);
        await _clock.WaitForNextTimerAsync();
        List<long> attached = [ReadAttachedGauge()];

        for (int look = 0; look < looks; look++)
        {
            _clock.Advance(AccountErasedConsumer.WatchInterval);
            await _clock.WaitForNextTimerAsync();
            attached.Add(ReadAttachedGauge());
        }

        return attached;
    }

    private long ReadAttachedGauge() =>
        GaugeReader.Read(_meterFactory, AccountConsumerStatus.AttachedGaugeName).Single().Value;

    private long? ReadParkedMessagesGauge() =>
        GaugeReader.Read(_meterFactory, AccountConsumerStatus.ParkedMessagesGaugeName).SingleOrDefault()?.Value;

    private static BasicDeliverEventArgs Delivery()
    {
        BasicProperties properties = new()
        {
            MessageId = Guid.NewGuid().ToString(),
            Type = nameof(AccountErased)
        };
        byte[] body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new AccountErased(Guid.NewGuid())));

        return new BasicDeliverEventArgs(
            consumerTag: "test",
            deliveryTag: DeliveryTag,
            redelivered: false,
            exchange: AccountEvents.Exchange,
            routingKey: AccountEvents.ErasedRoutingKey,
            properties: properties,
            body: body);
    }

    private sealed class StubEraseHandler : ICommandHandler<EraseTranslatorProfile.Command, Result>
    {
        private readonly Func<Result> _answer;

        public StubEraseHandler(Func<Result> answer)
        {
            _answer = answer;
        }

        public ValueTask<Result> Handle(EraseTranslatorProfile.Command command, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_answer());
    }

    /// <summary>
    /// One connection with one channel. The channel confirms a subscription the way the broker does, so
    /// the consumer counts as running and the test can cancel it, count the looks and see disposal.
    /// </summary>
    private sealed class BrokerStub
    {
        private readonly bool[] _channelOpenOnLooks;
        private readonly IChannel _channel = Substitute.For<IChannel>();
        private readonly TaskCompletionSource _consuming = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IAsyncBasicConsumer? _consumer;
        private int _looks;
        private int _connectionDisposals;

        public IConnection Connection { get; }

        public bool IsConnectionDisposed => Volatile.Read(ref _connectionDisposals) > 0;

        public async Task<bool> WaitUntilConsumingAsync()
        {
            Task finished = await Task.WhenAny(_consuming.Task, Task.Delay(WaitLimit));
            return finished == _consuming.Task;
        }

        public Task CancelSubscriptionAsync()
        {
            IAsyncBasicConsumer consumer = _consumer
                ?? throw new InvalidOperationException("Nothing has subscribed yet.");
            return consumer.HandleBasicCancelAsync(ConsumerTag);
        }

        public async Task<bool> WaitForLooksAsync(int looks)
        {
            using CancellationTokenSource waitLimit = new(WaitLimit);

            while (Volatile.Read(ref _looks) < looks && !waitLimit.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(5));
            }

            return Volatile.Read(ref _looks) >= looks;
        }

        /// <summary>
        /// The first channel is the consumer's; every later one is the given channel.
        /// </summary>
        public void OpenAfterTheConsumerChannel(IChannel countChannel) =>
            Connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(_channel), Task.FromResult(countChannel));

        public void RefuseEveryChannelAfterTheConsumerChannel() =>
            Connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
                .Returns(
                    Task.FromResult(_channel),
                    Task.FromException<IChannel>(new InvalidOperationException("The broker refused the channel.")));

        public static BrokerStub RefusingTheChannel()
        {
            BrokerStub broker = new(true);
            broker.Connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<IChannel>(new InvalidOperationException("The broker refused the channel.")));
            return broker;
        }

        public static BrokerStub WithoutTheAccountExchange()
        {
            BrokerStub broker = new(true);
            broker._channel.ExchangeDeclarePassiveAsync(AccountEvents.Exchange, Arg.Any<CancellationToken>())
                .Returns(Task.FromException(new OperationInterruptedException(new ShutdownEventArgs(
                    ShutdownInitiator.Peer, Constants.NotFound, "NOT_FOUND - no exchange 'lotro.accounts' in vhost '/'"))));
            return broker;
        }

        /// <summary>
        /// One "is open" answer per look; the last answer holds for every later look.
        /// </summary>
        public BrokerStub(params bool[] channelOpenOnLooks)
        {
            _channelOpenOnLooks = channelOpenOnLooks;

            IChannel channel = _channel;
            channel.IsOpen.Returns(_ => AnswerNextLook());
            AnswerQueueDeclare(channel, callInfo =>
                Task.FromResult(new QueueDeclareOk(callInfo.ArgAt<string>(0), messageCount: 0, consumerCount: 0)));
            channel.BasicConsumeAsync(
                    Arg.Any<string>(),
                    Arg.Any<bool>(),
                    Arg.Any<string>(),
                    Arg.Any<bool>(),
                    Arg.Any<bool>(),
                    Arg.Any<IDictionary<string, object?>?>(),
                    Arg.Any<IAsyncBasicConsumer>(),
                    Arg.Any<CancellationToken>())
                .Returns(async callInfo =>
                {
                    IAsyncBasicConsumer consumer = callInfo.Arg<IAsyncBasicConsumer>();
                    await consumer.HandleBasicConsumeOkAsync(ConsumerTag);
                    _consumer = consumer;
                    _consuming.TrySetResult();
                    return ConsumerTag;
                });

            Connection = Substitute.For<IConnection>();
            Connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(channel));
            Connection.DisposeAsync().Returns(_ =>
            {
                Interlocked.Increment(ref _connectionDisposals);
                return ValueTask.CompletedTask;
            });
        }

        private bool AnswerNextLook()
        {
            int look = Interlocked.Increment(ref _looks);
            return _channelOpenOnLooks[Math.Min(look, _channelOpenOnLooks.Length) - 1];
        }
    }
}
