using System.Threading.Channels;
using LotroKoniecDev.Tests.Shared;
using NSubstitute;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Messaging;

/// <summary>
/// The wait behind the tests that create queues on a real broker (#1856). The refusals here carry the codes
/// and the wording of a real broker whose quorum queue part was stopped.
/// </summary>
public sealed class BrokerReadinessTests
{
    private const string Refusal =
        "INTERNAL_ERROR - Cannot declare quorum queue 'emails' in vhost '/' on node 'rabbit@1': cluster_not_formed";

    private static readonly string[] Queues = ["emails", "emails.dlq"];
    private static readonly TimeSpan ShortLimit = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Ends a test whose wait would never end. A healthy run stays far below it.
    /// </summary>
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(30);

    private readonly IChannel _channel = Substitute.For<IChannel>();
    private readonly List<string> _steps = [];

    public static TheoryData<Exception> NotReadyYet() => new()
    {
        Refused(Constants.InternalError, Refusal, classId: 50, methodId: 10),
        new OperationInterruptedException(new ShutdownEventArgs(ShutdownInitiator.Library, 0, "End of stream")),
        new ChannelClosedException(new IOException("Broken pipe"))
    };

    [Theory]
    [MemberData(nameof(NotReadyYet))]
    public async Task DeclareWhenReadyAsync_BrokerRefusesAndThenAccepts_TriesAgainOnANewConnection(Exception refusal)
    {
        int declarations = 0;

        await BrokerReadiness.DeclareWhenReadyAsync(
            ConnectAsync,
            (_, _) => ++declarations == 1 ? Task.FromException(refusal) : Task.CompletedTask,
            Queues,
            TestLimit);

        _steps.ShouldBe(["connect", "disconnect", "connect", "disconnect"]);
    }

    [Fact]
    public async Task DeclareWhenReadyAsync_BrokerCannotBeReachedAtFirst_TriesAgain()
    {
        int connects = 0;
        int declarations = 0;

        await BrokerReadiness.DeclareWhenReadyAsync(
            cancellationToken => ++connects == 1
                ? Task.FromException<IConnection>(new BrokerUnreachableException(new IOException("Connection refused")))
                : ConnectAsync(cancellationToken),
            (_, _) =>
            {
                declarations++;
                return Task.CompletedTask;
            },
            Queues,
            TestLimit);

        declarations.ShouldBe(1);
    }

    public static TheoryData<Exception, string> AnswersUntilTheLimit() => new()
    {
        { Refused(Constants.InternalError, Refusal, classId: 50, methodId: 10), "cluster_not_formed" },
        { new BrokerUnreachableException(new IOException("Connection refused")), "endpoints were reachable" }
    };

    [Theory]
    [MemberData(nameof(AnswersUntilTheLimit))]
    public async Task DeclareWhenReadyAsync_BrokerRefusesUntilTheLimit_ThrowsWithTheQueuesTheTimeAndItsAnswer(
        Exception refusal, string answer)
    {
        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(() => BrokerReadiness.DeclareWhenReadyAsync(
            ConnectAsync,
            (_, _) => Task.FromException(refusal),
            Queues,
            ShortLimit).WaitAsync(TestLimit));

        exception.Message.ShouldContain("emails, emails.dlq within 1 s");
        exception.Message.ShouldContain(answer);
        exception.InnerException.ShouldBe(refusal);
    }

    [Theory]
    [InlineData("connect", 0)]
    [InlineData("channel", 1)]
    [InlineData("declaration", 1)]
    public async Task DeclareWhenReadyAsync_BrokerNeverAnswers_ThrowsAtTheLimitWithTheQueuesAndTheTime(
        string silentStep, int disconnects)
    {
        // A real channel waits for the silent broker again when it is disposed while it is open.
        _channel.DisposeAsync().Returns(new ValueTask(new TaskCompletionSource().Task));

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(() => BrokerReadiness.DeclareWhenReadyAsync(
            async cancellationToken =>
            {
                await AnswerAsync("connect", cancellationToken);
                IConnection connection = await ConnectAsync(cancellationToken);
                connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
                    .Returns(async call =>
                    {
                        await AnswerAsync("channel", call.Arg<CancellationToken>());
                        return _channel;
                    });
                return connection;
            },
            (_, cancellationToken) => AnswerAsync("declaration", cancellationToken),
            Queues,
            ShortLimit).WaitAsync(TestLimit));

        exception.Message.ShouldContain("emails, emails.dlq within 1 s");
        exception.Message.ShouldContain("last answer: none");
        _steps.Count(step => step == "disconnect").ShouldBe(disconnects);

        Task AnswerAsync(string step, CancellationToken cancellationToken) =>
            step == silentStep ? Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken) : Task.CompletedTask;
    }

    [Fact]
    public async Task DeclareWhenReadyAsync_BrokerRefusesAndThenGoesSilent_StillReportsTheRefusal()
    {
        Exception refusal = Refused(Constants.InternalError, Refusal, classId: 50, methodId: 10);
        int declarations = 0;

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(() => BrokerReadiness.DeclareWhenReadyAsync(
            ConnectAsync,
            (_, cancellationToken) => ++declarations == 1
                ? Task.FromException(refusal)
                : Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken),
            Queues,
            ShortLimit).WaitAsync(TestLimit));

        exception.Message.ShouldContain("cluster_not_formed");
        exception.InnerException.ShouldBe(refusal);
    }

    /// <summary>
    /// How the client reports its own limit on a call, and its own limit on a connect.
    /// </summary>
    public static TheoryData<Exception> LimitsOfTheClient() => new()
    {
        new OperationCanceledException("The client gave up."),
        new BrokerUnreachableException(new IOException("connection.start was never received"))
    };

    /// <summary>
    /// The publish helper counts them as "not ready yet", so the answer before them must stay.
    /// </summary>
    [Theory]
    [MemberData(nameof(LimitsOfTheClient))]
    public async Task TryUntilReadyAsync_BrokerRefusesAndThenTheClientGivesUp_StillReportsTheRefusal(Exception clientLimit)
    {
        Exception refusal = Refused(Constants.InternalError, Refusal, classId: 50, methodId: 10);
        int tries = 0;

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(() => BrokerReadiness.TryUntilReadyAsync(
            _ => Task.FromException(++tries == 1 ? refusal : clientLimit),
            _ => true,
            "The broker did not take the message",
            ShortLimit).WaitAsync(TestLimit));

        exception.Message.ShouldStartWith("The broker did not take the message within 1 s.");
        exception.Message.ShouldContain("cluster_not_formed");
        exception.InnerException.ShouldBe(refusal);
    }

    public static TheoryData<Exception> AnswersBeforeTheLastOne() => new()
    {
        new BrokerUnreachableException(new IOException("connection.start was never received")),
        Refused(Constants.InternalError, "INTERNAL_ERROR - Could not create binding due to timeout", classId: 50, methodId: 20)
    };

    [Theory]
    [MemberData(nameof(AnswersBeforeTheLastOne))]
    public async Task TryUntilReadyAsync_BrokerRefusesAfterAnotherAnswer_ReportsTheLastRefusal(Exception earlierAnswer)
    {
        Exception refusal = Refused(Constants.InternalError, Refusal, classId: 50, methodId: 10);
        int tries = 0;

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(() => BrokerReadiness.TryUntilReadyAsync(
            _ => Task.FromException(++tries == 1 ? earlierAnswer : refusal),
            _ => true,
            "The broker did not take the message",
            ShortLimit).WaitAsync(TestLimit));

        exception.Message.ShouldContain("cluster_not_formed");
        exception.InnerException.ShouldBe(refusal);
    }

    [Fact]
    public async Task TryUntilReadyAsync_FirstAnswerComesAfterTheLimit_ReportsIt()
    {
        Exception refusal = Refused(Constants.InternalError, Refusal, classId: 50, methodId: 10);

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(() => BrokerReadiness.TryUntilReadyAsync(
            async cancellationToken =>
            {
                TaskCompletionSource limitReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await using CancellationTokenRegistration registration = cancellationToken.Register(limitReached.SetResult);
                await limitReached.Task;
                throw refusal;
            },
            _ => true,
            "The broker did not take the message",
            ShortLimit).WaitAsync(TestLimit));

        exception.Message.ShouldContain("cluster_not_formed");
        exception.InnerException.ShouldBe(refusal);
    }

    public static TheoryData<Exception> DefectsOfTheDeclaration() => new()
    {
        Refused(Constants.NotFound, "NOT_FOUND - no exchange 'lotro.accounts' in vhost '/'", classId: 40, methodId: 10),
        Refused(Constants.PreconditionFailed, "PRECONDITION_FAILED - inequivalent arg 'x-delivery-limit'", classId: 50, methodId: 10),
        new InvalidOperationException("The declaration has a defect.")
    };

    [Theory]
    [MemberData(nameof(DefectsOfTheDeclaration))]
    public async Task DeclareWhenReadyAsync_DeclarationIsWrong_ThrowsTheErrorAfterOneTry(Exception defect)
    {
        Exception exception = await Should.ThrowAsync<Exception>(() => BrokerReadiness.DeclareWhenReadyAsync(
            ConnectAsync,
            (_, _) => Task.FromException(defect),
            Queues,
            TestLimit));

        exception.ShouldBe(defect);
        _steps.ShouldBe(["connect", "disconnect"]);
    }

    private static OperationInterruptedException Refused(int replyCode, string replyText, int classId, int methodId) =>
        new(new ShutdownEventArgs(
            ShutdownInitiator.Peer, (ushort)replyCode, replyText, (ushort)classId, (ushort)methodId));

    private Task<IConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        IConnection connection = Substitute.For<IConnection>();
        connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(_channel));
        connection.DisposeAsync().Returns(_ =>
        {
            _steps.Add("disconnect");
            return ValueTask.CompletedTask;
        });
        _steps.Add("connect");

        return Task.FromResult(connection);
    }
}
