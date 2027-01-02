using System.Collections;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Outbox;
using LotroKoniecDev.SharedKernel.IntegrationEvents;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.Tests.Shared;
using OpenTelemetry.Metrics;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Xunit.Abstractions;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Messaging;

/// <summary>
/// The only suite where the confirmation-e-mail pipeline runs end to end with nothing faked between the
/// database and SMTP: the outbox row, the real relay, the real <see cref="RabbitMqMessagePublisher"/>, a
/// real broker, and the real <c>EmailDispatchConsumer</c> with its processor choice and duplicate check.
/// Everywhere else <see cref="SpyMessagePublisher"/> replaces the broker step, so only here do the
/// consumer's ack and reject decisions meet a real broker.
/// </summary>
/// <remarks>
/// The retry ladder is not driven here. Its rules and its real pauses are in
/// <c>EmailDispatchConsumerTests</c>, what a failed processing writes to the inbox is in
/// <c>InboxDeduplicationTests</c>, and parking after the delivery limit is in
/// <c>DeadLetterTopologyTests</c>.
/// </remarks>
public sealed class EmailConfirmationPipelineTests : IClassFixture<BrokeredAuthSystemApiFactory>, IAsyncLifetime
{
    private static readonly TimeSpan DeliveryTimeout = RabbitMqBrokerFixture.WaitLimit;
    private static readonly TimeSpan EmptyQueueGrace = TimeSpan.FromSeconds(2);

    private readonly BrokeredAuthSystemApiFactory _factory;
    private readonly TestApiClient _apiClient;
    private readonly SpyAccountConfirmationEmailSender _confirmationEmailSpy;
    private readonly ITestOutputHelper _output;
    private readonly Bogus.Faker _faker = new();

    public async Task InitializeAsync()
    {
        _confirmationEmailSpy.Reset();

        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        CleanerService cleaner = scope.ServiceProvider.GetRequiredService<CleanerService>();
        await cleaner.CleanAsync();

        // A test that ended with failed publishes leaves the relay in a long pause. With no row left, this pass
        // is clean, and the pauses start again from the shortest.
        _factory.Services.GetRequiredService<OutboxSignal>().Notify();

        // The factory declared the topology before the host started. This puts back what a failed test left
        // deleted, because a purge of a missing queue fails.
        await using IConnection connection = await _factory.Broker.ConnectAsync(CancellationToken.None);
        await using IChannel channel = await connection.CreateChannelAsync();
        await RabbitMqTopologyDeclaration.DeclareAsync(channel, CancellationToken.None);
        await channel.QueuePurgeAsync(RabbitMqTopology.EmailQueue);
        await channel.QueuePurgeAsync(RabbitMqTopology.EmailDeadLetterQueue);
    }

    /// <summary>
    /// The runner prints this below the error of a failed test.
    /// </summary>
    public async Task DisposeAsync()
    {
        _output.WriteLine(await OutboxAssertions.DescribeOutboxAsync(_factory));
    }

    [Fact]
    public async Task Pipeline_ShouldDeliverExactlyOneConfirmationEmail_WhenAnActivationMailIsQueued()
    {
        // Act: the helper commits the account and its outbox row, as a release before #1151 did
        (TestAccount request, IdentityId identityId) = await UserFactory.RegisterRandomUserUnconfirmedAsync(
            _apiClient, _faker, _confirmationEmailSpy);

        // Assert: the e-mail went out once, to the registered address, with a usable token. The helper
        // waited for it.
        _confirmationEmailSpy.ConfirmationEmailsTo(request.Email).ShouldHaveSingleItem()
            .ConfirmationToken.ShouldNotBeNullOrWhiteSpace();

        // The outbox row was published and marked on the first attempt
        OutboxMessage? outboxRow = await WaitForOutboxRowAsync(
            row => row.Payload.Contains(identityId.Value.ToString(), StringComparison.OrdinalIgnoreCase)
                   && row.ProcessedOn != null);
        outboxRow.ShouldNotBeNull();
        outboxRow.Attempts.ShouldBe(0);
        outboxRow.LastError.ShouldBeNull();

        // The delivery was recorded for deduplication, a moment after the mail went out, and nothing was
        // left on the broker
        (await WaitForInboxRowsAsync(outboxRow.Id, DeliveryTimeout)).ShouldBe(1);
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailQueue, EmptyQueueGrace)).ShouldBeNull();
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, EmptyQueueGrace)).ShouldBeNull();
    }

    /// <summary>
    /// The sign-up form's message over the real wire. The relay cuts the address out of its row after the
    /// publish, and the consumer still gets it, because it reads the broker's copy (ADR-0093).
    /// </summary>
    [Fact]
    public async Task Pipeline_ShouldDeliverOneRegistrationLinkAndCutTheRow_WhenTheSignUpFormIsSent()
    {
        // Arrange
        string email = UserFactory.GenerateUniqueEmail(_faker);

        // Act
        using HttpResponseMessage response = await _apiClient.Http.PostAsJsonAsync(
            new Uri("auth/register", UriKind.Relative),
            new RegisterRequest(email, AcceptedPrivacyPolicy: true, AcceptedTermsOfService: true));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await _confirmationEmailSpy.WaitForRegistrationLinkAsync(email)).ShouldNotBeNullOrWhiteSpace();

        OutboxMessage? outboxRow = await WaitForOutboxRowAsync(
            row => row.Type == nameof(RegistrationRequested) && row.ProcessedOn != null);
        outboxRow.ShouldNotBeNull();
        outboxRow.Payload.ShouldBe("{}");
        (await WaitForInboxRowsAsync(outboxRow.Id, DeliveryTimeout)).ShouldBe(1);
        _confirmationEmailSpy.RegistrationLinkEmailsTo(email).ShouldHaveSingleItem();
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, EmptyQueueGrace)).ShouldBeNull();
    }

    [Fact]
    public async Task Consumer_ShouldAckWithoutSecondEmail_WhenTheSameMessageIdIsDeliveredAgain()
    {
        // Arrange: a fully delivered message, then the same one published again over the wire (the
        // relay's crash window: published but not yet marked processed, so published again later)
        (TestAccount request, IdentityId identityId) = await UserFactory.RegisterRandomUserUnconfirmedAsync(
            _apiClient, _faker, _confirmationEmailSpy);
        OutboxMessage? outboxRow = await WaitForOutboxRowAsync(
            row => row.Payload.Contains(identityId.Value.ToString(), StringComparison.OrdinalIgnoreCase)
                   && row.ProcessedOn != null);
        outboxRow.ShouldNotBeNull();
        int sendsAfterFirstDelivery = _confirmationEmailSpy.ConfirmationEmailsTo(request.Email).Count;

        // Act: same payload, same type, same message id, over the real wire
        IMessagePublisher publisher = _factory.Services.GetRequiredService<IMessagePublisher>();
        await publisher.PublishWhenReachableAsync(
            RabbitMqTopology.EmailsExchange,
            RabbitMqTopology.EmailConfirmationRoutingKey,
            outboxRow.Type,
            outboxRow.Payload,
            outboxRow.Id);

        // Assert: the duplicate is consumed (queue drains), acked (no parking) and suppressed
        (await WaitUntilQueueEmptyAsync(RabbitMqTopology.EmailQueue, DeliveryTimeout))
            .ShouldBeTrue("the duplicate was never taken from the queue");
        await Task.Delay(TimeSpan.FromSeconds(1));
        _confirmationEmailSpy.ConfirmationEmailsTo(request.Email).Count.ShouldBe(sendsAfterFirstDelivery);
        (await CountInboxRowsAsync(outboxRow.Id)).ShouldBe(1);
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, EmptyQueueGrace)).ShouldBeNull();
    }

    [Theory]
    [InlineData("this is not json at all")]
    [InlineData("{}")]
    [InlineData("""{"IdentityUserId":"not-a-guid"}""")]
    public async Task Consumer_ShouldParkDeliveryInDeadLetterQueue_WhenThePayloadIsPoison(string poisonPayload)
    {
        // Act: a valid message id and a registered type, so the reject decision can only come
        // from the payload
        Guid messageId = Guid.CreateVersion7();
        IMessagePublisher publisher = _factory.Services.GetRequiredService<IMessagePublisher>();
        await publisher.PublishWhenReachableAsync(
            RabbitMqTopology.EmailsExchange,
            RabbitMqTopology.EmailConfirmationRoutingKey,
            nameof(EmailConfirmationRequested),
            poisonPayload,
            messageId);

        // Assert: parked on first sight, no e-mail, no dedup record
        BasicGetResult dead =
            (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, DeliveryTimeout)).ShouldNotBeNull();
        Encoding.UTF8.GetString(dead.Body.ToArray()).ShouldBe(poisonPayload);
        FirstDeathReason(dead.BasicProperties).ShouldBe("rejected");
        _confirmationEmailSpy.ConfirmationEmailCountToAnyInbox.ShouldBe(0);
        (await CountInboxRowsAsync(messageId)).ShouldBe(0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    public async Task Consumer_ShouldParkDeliveryInDeadLetterQueue_WhenTheMessageIdIsUnusable(string? rawMessageId)
    {
        // Arrange: a real unconfirmed user, so a processed delivery would send an e-mail: the only
        // thing broken about this message is the id the inbox would deduplicate on
        (TestAccount request, IdentityId identityId) = await UserFactory.RegisterRandomUserUnconfirmedAsync(
            _apiClient, _faker, _confirmationEmailSpy);
        _confirmationEmailSpy.Reset();
        string validPayload = JsonSerializer.Serialize(new EmailConfirmationRequested(identityId.Value));

        // Act: raw publish: the real publisher always stamps a valid id, the wire does not
        await PublishRawAsync(validPayload, rawMessageId);

        // Assert: parked instead of processed blind, and no e-mail went out
        BasicGetResult dead =
            (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, DeliveryTimeout)).ShouldNotBeNull();
        Encoding.UTF8.GetString(dead.Body.ToArray()).ShouldBe(validPayload);
        FirstDeathReason(dead.BasicProperties).ShouldBe("rejected");
        _confirmationEmailSpy.ConfirmationEmailsTo(request.Email).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("TypeNobodyRegistered")]
    public async Task Consumer_ShouldParkDeliveryInDeadLetterQueue_WhenTheMessageTypeIsMissingOrUnregistered(
        string? messageType)
    {
        // Arrange: a real unconfirmed user and a perfectly readable payload: the only thing
        // broken about this delivery is the type property the registry selects processors by
        // (ADR-0038), so a redelivery could never fix it
        (TestAccount request, IdentityId identityId) = await UserFactory.RegisterRandomUserUnconfirmedAsync(
            _apiClient, _faker, _confirmationEmailSpy);
        _confirmationEmailSpy.Reset();
        Guid messageId = Guid.CreateVersion7();
        string validPayload = JsonSerializer.Serialize(new EmailConfirmationRequested(identityId.Value));

        // Act: raw publish: the real publisher refuses to send without a type, the wire does not
        await PublishRawAsync(validPayload, messageId.ToString(), messageType);

        // Assert: parked on first sight, no e-mail, no dedup record
        BasicGetResult dead =
            (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, DeliveryTimeout)).ShouldNotBeNull();
        Encoding.UTF8.GetString(dead.Body.ToArray()).ShouldBe(validPayload);
        FirstDeathReason(dead.BasicProperties).ShouldBe("rejected");
        _confirmationEmailSpy.ConfirmationEmailsTo(request.Email).ShouldBeEmpty();
        (await CountInboxRowsAsync(messageId)).ShouldBe(0);
    }

    [Fact]
    public async Task Consumer_ShouldAckWithoutEmailAndWithoutParking_WhenTheUserNoLongerExists()
    {
        // Act: a payload whose user id matches no account (registered, then vanished): redelivery
        // could never change the outcome, so the ack-and-record contract applies, not the DLQ
        Guid messageId = Guid.CreateVersion7();
        string payload = JsonSerializer.Serialize(new EmailConfirmationRequested(Guid.CreateVersion7()));
        IMessagePublisher publisher = _factory.Services.GetRequiredService<IMessagePublisher>();
        await publisher.PublishWhenReachableAsync(
            RabbitMqTopology.EmailsExchange,
            RabbitMqTopology.EmailConfirmationRoutingKey,
            nameof(EmailConfirmationRequested),
            payload,
            messageId);

        // Assert: the inbox record doubles as the "consumer finished" signal
        int inboxRows = await WaitForInboxRowsAsync(messageId, DeliveryTimeout);
        inboxRows.ShouldBe(1);
        _confirmationEmailSpy.ConfirmationEmailCountToAnyInbox.ShouldBe(0);
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailQueue, EmptyQueueGrace)).ShouldBeNull();
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, EmptyQueueGrace)).ShouldBeNull();
    }

    [Fact]
    public async Task Pipeline_ShouldRecoverAndDeliver_WhenTheBrokerDropsEveryConnection()
    {
        // Arrange: a warm pipeline (consumer attached, publisher connected), then the broker
        // kills every client connection: the deploy/restart scenario both sides must survive
        await UserFactory.RegisterRandomUserUnconfirmedAsync(_apiClient, _faker, _confirmationEmailSpy);
        await _factory.Broker.CloseAllConnectionsAsync();

        // Act: a new outbox row right after the cut. Its publish may meet the dead connection; the relay's own
        // retry then delivers it.
        (TestAccount secondRequest, IdentityId secondIdentityId) =
            await UserFactory.RegisterRandomUserUnconfirmedAsync(_apiClient, _faker, _confirmationEmailSpy);

        // Assert: the second e-mail arrived through rebuilt connections, exactly once
        _confirmationEmailSpy.ConfirmationEmailsTo(secondRequest.Email).ShouldHaveSingleItem();

        OutboxMessage? recoveredRow = await WaitForOutboxRowAsync(
            row => row.Payload.Contains(secondIdentityId.Value.ToString(), StringComparison.OrdinalIgnoreCase)
                   && row.ProcessedOn != null);
        recoveredRow.ShouldNotBeNull();
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailQueue, EmptyQueueGrace)).ShouldBeNull();
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, EmptyQueueGrace)).ShouldBeNull();
    }

    [Fact]
    public async Task Pipeline_ShouldDeliverTheNextConfirmationEmail_WhenTheQueueWasDeletedAndDeclaredAgain()
    {
        // Arrange: a warm pipeline, with the consumer attached
        await UserFactory.RegisterRandomUserUnconfirmedAsync(_apiClient, _faker, _confirmationEmailSpy);

        // Act: the queue is deleted, as when its arguments change on a live box. That cancels the
        // subscription, and automatic recovery does not bring it back (#1088). A publish is refused until
        // the consumer declares the queue again, so the test waits for that before it writes a row.
        await DeleteQueueAsync(RabbitMqTopology.EmailQueue);
        (await WaitUntilQueueHasConsumerAsync(RabbitMqTopology.EmailQueue, DeliveryTimeout)).ShouldBeTrue(
            $"the e-mail consumer did not subscribe to {RabbitMqTopology.EmailQueue} again within {DeliveryTimeout.TotalSeconds:0} s");
        (TestAccount request, IdentityId _) = await UserFactory.RegisterRandomUserUnconfirmedAsync(
            _apiClient, _faker, _confirmationEmailSpy);

        // Assert: the helper waited for the mail
        _confirmationEmailSpy.ConfirmationEmailsTo(request.Email).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Relay_ShouldTryAgainWithinSeconds_WhenTheBrokerRefusesTheMessage()
    {
        // Arrange: only the translation system binds a queue for this message (ADR-0065), and none runs here,
        // so the broker refuses every publish
        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
        {
            AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.OutboxMessages.Add(OutboxMessage.Create(
                nameof(AccountErased),
                JsonSerializer.Serialize(new AccountErased(Guid.CreateVersion7())),
                DateTimeOffset.UtcNow));

            // Act: the commit wakes the relay once; every later try is the relay's own
            await db.SaveChangesAsync();
        }

        // Assert: with production's pauses the third try comes after 90 seconds, longer than this wait, so
        // the test also pins the short pauses of this host (#1471). An earlier try can fail for another
        // reason, such as a busy broker, so the wait also looks for the refusal.
        OutboxMessage? refusedRow = await WaitForOutboxRowAsync(
            row => row.Attempts >= 3
                   && row.LastError!.Contains(AccountEvents.ErasedRoutingKey, StringComparison.Ordinal));
        refusedRow.ShouldNotBeNull(
            $"the broker did not refuse a third or later try within {DeliveryTimeout.TotalSeconds:0} s");
        refusedRow.ProcessedOn.ShouldBeNull();
    }

    [Fact]
    public async Task GetHealth_ShouldReportTheBrokerHealthy_WhenTheBrokerIsUp()
    {
        // Act: the base factory proves the Unhealthy side against a dead port; this host is the
        // only one where RabbitMqHealthCheck can prove its Healthy verdict against a live broker
        string? status = await WaitForBrokerHealthAsync(DeliveryTimeout);

        // Assert: the overall status still reflects the dead SMTP port, so only the rabbitmq entry is
        // this test's subject
        status.ShouldBe("Healthy");
    }

    /// <summary>
    /// The number behind the parked message alert (#1087).
    /// </summary>
    [Fact]
    public async Task ParkedMessagesGauge_ShouldCountAParkedMessageUntilSomebodyRemovesIt()
    {
        // Arrange: the class setup empties the parking queue
        long? whileTheQueueIsEmpty = await WaitForParkedMessagesAsync(0);

        // Act: a message with no id is parked on first sight
        await PublishRawAsync("{}", messageId: null);
        long? whileTheMessageIsParked = await WaitForParkedMessagesAsync(1);
        await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, DeliveryTimeout);
        long? afterItWasRemoved = await WaitForParkedMessagesAsync(0);

        // Assert
        new[] { whileTheQueueIsEmpty, whileTheMessageIsParked, afterItWasRemoved }.ShouldBe([0, 1, 0]);
    }

    /// <summary>
    /// The consumer stays attached, so without the declare on each look the parking queue would stay gone and
    /// its alert blind.
    /// </summary>
    [Fact]
    public async Task ParkingQueue_ShouldComeBackAndBeCounted_WhenSomebodyDeletedIt()
    {
        // Arrange
        (await WaitUntilQueueHasConsumerAsync(RabbitMqTopology.EmailQueue, DeliveryTimeout)).ShouldBeTrue();
        await DeleteQueueAsync(RabbitMqTopology.EmailDeadLetterQueue);

        // Act: the broker parks a message through this exchange, and refuses it until the queue is bound again
        await PublishOnceRoutedAsync(RabbitMqTopology.EmailsDeadLetterExchange, DeliveryTimeout);

        // Assert
        (await WaitForParkedMessagesAsync(1)).ShouldBe(1);
    }

    /// <summary>
    /// The publisher declares only when it opens its channel, and a refused message leaves that channel open, so
    /// only the consumer's look can put the binding back.
    /// </summary>
    [Fact]
    public async Task Pipeline_ShouldDeliverTheNextConfirmationEmail_WhenSomebodyRemovedTheBinding()
    {
        // Arrange: a warm pipeline, with the consumer attached and the publisher's channel open
        await UserFactory.RegisterRandomUserUnconfirmedAsync(_apiClient, _faker, _confirmationEmailSpy);
        await using IConnection connection = await _factory.Broker.ConnectAsync(CancellationToken.None);
        await using IChannel channel = await connection.CreateChannelAsync();
        await channel.QueueUnbindAsync(
            RabbitMqTopology.EmailQueue,
            RabbitMqTopology.EmailsExchange,
            RabbitMqTopology.EmailBindingPattern);

        // Act: the broker refuses the message until the queue is bound again, and the relay's retry delivers it
        (TestAccount request, IdentityId _) = await UserFactory.RegisterRandomUserUnconfirmedAsync(
            _apiClient, _faker, _confirmationEmailSpy);

        // Assert: the helper waited for the mail
        _confirmationEmailSpy.ConfirmationEmailsTo(request.Email).ShouldHaveSingleItem();
    }

    /// <summary>
    /// A meter the start-up code does not add never leaves the process, and both alerts then stay quiet for
    /// good.
    /// </summary>
    [Fact]
    public async Task BrokerGauges_ShouldReachTheMetricExporter()
    {
        // Arrange: the parked gauge reports nothing before the first count
        await WaitForParkedMessagesAsync(0);

        // Act
        _factory.Services.GetRequiredService<MeterProvider>().ForceFlush();

        // Assert
        _factory.ExportedMetrics.Names.ShouldContain(EmailConsumerStatus.AttachedGaugeName);
        _factory.ExportedMetrics.Names.ShouldContain(EmailConsumerStatus.ParkedMessagesGaugeName);
    }

    public EmailConfirmationPipelineTests(BrokeredAuthSystemApiFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
        _confirmationEmailSpy = factory.Services.GetRequiredService<SpyAccountConfirmationEmailSender>();

        JsonSerializerOptions jsonSerializerOptions =
            factory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        _apiClient = new TestApiClient(factory.CreateClient(), jsonSerializerOptions, factory.Services);
    }

    /// <summary>
    /// Returns the last number read, which is the expected one unless the time ran out. <c>null</c> means that
    /// the gauge reported nothing.
    /// </summary>
    private async Task<long?> WaitForParkedMessagesAsync(long expected)
    {
        IMeterFactory meterFactory = _factory.Services.GetRequiredService<IMeterFactory>();
        Stopwatch elapsed = Stopwatch.StartNew();

        while (true)
        {
            long? value = GaugeReader.Read(meterFactory, EmailConsumerStatus.ParkedMessagesGaugeName).SingleOrDefault()?.Value;
            if (value == expected || elapsed.Elapsed >= DeliveryTimeout)
            {
                return value;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
    }

    private async Task PublishRawAsync(string payload, string? messageId, string? messageType = null)
    {
        await using IConnection connection = await _factory.Broker.ConnectAsync(CancellationToken.None);
        await using IChannel channel = await connection.CreateChannelAsync();

        BasicProperties properties = new()
        {
            MessageId = messageId,
            Type = messageType,
            DeliveryMode = DeliveryModes.Persistent
        };

        await channel.BasicPublishAsync(
            exchange: RabbitMqTopology.EmailsExchange,
            routingKey: RabbitMqTopology.EmailConfirmationRoutingKey,
            mandatory: true,
            basicProperties: properties,
            body: Encoding.UTF8.GetBytes(payload));
    }

    /// <summary>
    /// Routing and dead-lettering are asynchronous in the broker, so this polls. The read acknowledges the
    /// message, which every caller is fine with.
    /// </summary>
    private async Task<BasicGetResult?> GetWithinTimeoutAsync(string queue, TimeSpan timeout)
    {
        await using IConnection connection = await _factory.Broker.ConnectAsync(CancellationToken.None);
        await using IChannel channel = await connection.CreateChannelAsync();

        Stopwatch elapsed = Stopwatch.StartNew();

        while (true)
        {
            BasicGetResult? delivery = await channel.BasicGetAsync(queue, autoAck: true);
            if (delivery is not null)
            {
                return delivery;
            }

            if (elapsed.Elapsed >= timeout)
            {
                return null;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
    }

    /// <summary>
    /// Returns the last status of the <c>rabbitmq</c> entry. The check gives up on the broker after 5
    /// seconds, so a busy one is asked again.
    /// </summary>
    private async Task<string?> WaitForBrokerHealthAsync(TimeSpan timeout)
    {
        Stopwatch elapsed = Stopwatch.StartNew();

        while (true)
        {
            using HttpResponseMessage response = await _apiClient.Http.GetAsync(new Uri("/health", UriKind.Relative));
            using JsonDocument report = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            string? status = report.RootElement.GetProperty("checks").EnumerateArray()
                .Single(check => check.GetProperty("name").GetString() == "rabbitmq")
                .GetProperty("status").GetString();

            if (status == "Healthy" || elapsed.Elapsed >= timeout)
            {
                return status;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
    }

    private async Task DeleteQueueAsync(string queue)
    {
        await using IConnection connection = await _factory.Broker.ConnectAsync(CancellationToken.None);
        await using IChannel channel = await connection.CreateChannelAsync();
        await channel.QueueDeleteAsync(queue);
    }

    /// <summary>
    /// Says whether the consumer subscribed before the time ran out. The subscription comes after the
    /// bindings, so a publish from then on is routed. A look at a missing queue closes the channel, so every
    /// look opens its own.
    /// </summary>
    private async Task<bool> WaitUntilQueueHasConsumerAsync(string queue, TimeSpan timeout)
    {
        await using IConnection connection = await _factory.Broker.ConnectAsync(CancellationToken.None);

        Stopwatch elapsed = Stopwatch.StartNew();

        while (elapsed.Elapsed < timeout)
        {
            try
            {
                await using IChannel channel = await connection.CreateChannelAsync();
                if (await channel.ConsumerCountAsync(queue) > 0)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is OperationInterruptedException or OperationCanceledException or TimeoutException)
            {
                // The queue has not been declared again yet, or the broker was too busy to answer in time.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        return false;
    }

    private async Task PublishOnceRoutedAsync(string exchange, TimeSpan timeout)
    {
        await using IConnection connection = await _factory.Broker.ConnectAsync(CancellationToken.None);
        await using IChannel channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true));

        Stopwatch elapsed = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                await channel.BasicPublishAsync(
                    exchange,
                    routingKey: string.Empty,
                    mandatory: true,
                    new BasicProperties { DeliveryMode = DeliveryModes.Persistent },
                    body: "{}"u8.ToArray());
                return;
            }
            catch (PublishException) when (elapsed.Elapsed < timeout)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }

    /// <summary>
    /// Says whether the queue was empty before the time ran out.
    /// </summary>
    private async Task<bool> WaitUntilQueueEmptyAsync(string queue, TimeSpan timeout)
    {
        await using IConnection connection = await _factory.Broker.ConnectAsync(CancellationToken.None);
        await using IChannel channel = await connection.CreateChannelAsync();

        Stopwatch elapsed = Stopwatch.StartNew();

        while (elapsed.Elapsed < timeout)
        {
            uint messageCount = await channel.MessageCountAsync(queue);
            if (messageCount == 0)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        return false;
    }

    /// <summary>
    /// Returns the latest read, or null; the assertions stay in the test.
    /// </summary>
    private async Task<OutboxMessage?> WaitForOutboxRowAsync(Func<OutboxMessage, bool> predicate)
    {
        using CancellationTokenSource timeout = new(DeliveryTimeout);

        while (true)
        {
            await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
            AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

            List<OutboxMessage> rows = await db.OutboxMessages.AsNoTracking().ToListAsync();
            OutboxMessage? match = rows.FirstOrDefault(predicate);

            if (match is not null || timeout.IsCancellationRequested)
            {
                return match;
            }

            await Task.Delay(100);
        }
    }

    private async Task<int> WaitForInboxRowsAsync(Guid messageId, TimeSpan timeout)
    {
        using CancellationTokenSource waitWindow = new(timeout);

        while (true)
        {
            int count = await CountInboxRowsAsync(messageId);
            if (count > 0 || waitWindow.IsCancellationRequested)
            {
                return count;
            }

            await Task.Delay(100);
        }
    }

    private async Task<int> CountInboxRowsAsync(Guid messageId)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.InboxMessages.AsNoTracking().CountAsync(row => row.MessageId == messageId);
    }

    /// <summary>
    /// Reads the reason of the first (most recent) <c>x-death</c> entry the broker stamped on a
    /// dead-lettered message.
    /// </summary>
    private static string? FirstDeathReason(IReadOnlyBasicProperties properties)
    {
        if (properties.Headers is not { } headers
            || !headers.TryGetValue("x-death", out object? deathsRaw)
            || deathsRaw is not IList { Count: > 0 } deaths
            || deaths[0] is not IDictionary firstDeath
            || !firstDeath.Contains("reason"))
        {
            return null;
        }

        return firstDeath["reason"] is byte[] reason ? Encoding.UTF8.GetString(reason) : null;
    }
}
