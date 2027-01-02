using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.SharedKernel.IntegrationEvents;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Messaging;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Messaging;

/// <summary>
/// The TMS end of ADR-0065 against a real broker: an <see cref="AccountErased"/> published like the
/// AuthSystem's relay does erases the profile, and a message that can never be handled is parked, not
/// looped or lost.
/// </summary>
public sealed class AccountErasedConsumerTests : IClassFixture<BrokeredTranslationSystemApiFactory>, IAsyncLifetime
{
    private static readonly TimeSpan WaitLimit = BrokeredTranslationSystemApiFactory.WaitLimit;
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 0, 0, 0, TimeSpan.Zero);

    private readonly BrokeredTranslationSystemApiFactory _factory;
    private IConnection? _connection;
    private IChannel? _channel;

    public AccountErasedConsumerTests(BrokeredTranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private IChannel Channel => _channel ?? throw new InvalidOperationException("The channel is not open.");

    public async Task InitializeAsync()
    {
        _factory.ErasureFailures.FailNext(0);
        await _factory.ResetDatabaseAsync("TRUNCATE translation.\"Translators\" CASCADE;");

        _connection = await _factory.ConnectToBrokerAsync(CancellationToken.None);
        _channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true));

        // The factory declared all this before the host started. This puts back what a failed test left deleted.
        await Channel.ExchangeDeclareAsync(AccountEvents.Exchange, ExchangeType.Topic, durable: true, autoDelete: false);
        await AccountEventsTopology.DeclareAsync(Channel, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task AccountErased_PublishedLikeTheRelayDoes_ShouldEraseTheProfile()
    {
        // Arrange
        Guid identity = Guid.NewGuid();
        TranslatorId translatorId = await SeedTranslatorAsync(identity);

        // Act
        await PublishAsync(nameof(AccountErased), JsonSerializer.Serialize(new AccountErased(identity)), Guid.NewGuid());

        // Assert
        Translator profile = await WaitForProfileAsync(
            translatorId, translator => translator.DisplayName.Value == Translator.ErasedDisplayName);
        profile.DisplayName.Value.ShouldBe("Usunięte konto");
        profile.Email.ShouldBeNull();
    }

    [Fact]
    public async Task AccountErased_WhileTheDatabaseFailsLongerThanTheDeliveryLimit_ShouldBeRetriedUntilItErasesTheProfile()
    {
        // Arrange: more failures in a row than the delivery limit. An outage must never park an erasure
        // (ADR-0065 §4).
        Guid identity = Guid.NewGuid();
        TranslatorId translatorId = await SeedTranslatorAsync(identity);
        Guid messageId = Guid.NewGuid();
        _factory.ErasureFailures.FailNext(AccountEventsTopology.ErasedDeliveryLimit + 2);

        // Act
        await PublishAsync(nameof(AccountErased), JsonSerializer.Serialize(new AccountErased(identity)), messageId);

        // Assert
        Translator profile = await WaitForProfileAsync(
            translatorId, translator => translator.DisplayName.Value == Translator.ErasedDisplayName);
        profile.DisplayName.Value.ShouldBe("Usunięte konto");
        _factory.ErasureFailures.Remaining.ShouldBe(0);
        (await WaitForDeadLetterAsync(messageId, TimeSpan.FromSeconds(2))).ShouldBeFalse();
    }

    [Fact]
    public async Task AccountErased_ThatFailsTheSameWayEveryTime_ShouldBeParkedAtTheDeliveryLimit()
    {
        // Arrange: a bug, not an outage.
        Guid identity = Guid.NewGuid();
        await SeedTranslatorAsync(identity);
        Guid messageId = Guid.NewGuid();
        _factory.ErasureFailures.FailNext(int.MaxValue, () => new InvalidOperationException("simulated bug"));

        // Act
        await PublishAsync(nameof(AccountErased), JsonSerializer.Serialize(new AccountErased(identity)), messageId);

        // Assert
        (await WaitForDeadLetterAsync(messageId)).ShouldBeTrue();
    }

    [Fact]
    public async Task Consumer_AfterTheBrokerCancelledItsSubscription_ShouldAttachAgain()
    {
        // Arrange: deleting the queue, the way to change its arguments, cancels the subscription, which
        // automatic recovery does not bring back.
        await WaitUntilAttachedAsync();
        await Channel.QueueDeleteAsync(AccountEventsTopology.ErasedQueue);
        Guid identity = Guid.NewGuid();
        TranslatorId translatorId = await SeedTranslatorAsync(identity);

        // Act: the publish is refused until the consumer has declared the queue again.
        await PublishOnceTheQueueIsBackAsync(JsonSerializer.Serialize(new AccountErased(identity)));

        // Assert
        Translator profile = await WaitForProfileAsync(
            translatorId, translator => translator.DisplayName.Value == Translator.ErasedDisplayName);
        profile.DisplayName.Value.ShouldBe("Usunięte konto");
    }

    [Fact]
    public async Task Message_OfAnUnknownType_ShouldBeParkedInTheDeadLetterQueue()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();

        // Act
        await PublishAsync("EmailChangeRequested", JsonSerializer.Serialize(new AccountErased(Guid.NewGuid())), messageId);

        // Assert
        (await WaitForDeadLetterAsync(messageId)).ShouldBeTrue();
    }

    [Fact]
    public async Task AccountErased_WithAnUnreadablePayload_ShouldBeParkedInTheDeadLetterQueue()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();

        // Act
        await PublishAsync(nameof(AccountErased), "{\"IdentityUserId\":\"not-a-guid\"}", messageId);

        // Assert
        (await WaitForDeadLetterAsync(messageId)).ShouldBeTrue();
    }

    /// <summary>
    /// The number behind the parked message alert (#1087).
    /// </summary>
    [Fact]
    public async Task ParkedMessagesGauge_ShouldCountAParkedMessageUntilSomebodyRemovesIt()
    {
        // Arrange
        await Channel.QueuePurgeAsync(AccountEventsTopology.ErasedDeadLetterQueue);
        long? whileTheQueueIsEmpty = await WaitForParkedMessagesAsync(0);
        Guid messageId = Guid.NewGuid();

        // Act
        await PublishAsync("EmailChangeRequested", JsonSerializer.Serialize(new AccountErased(Guid.NewGuid())), messageId);
        long? whileTheMessageIsParked = await WaitForParkedMessagesAsync(1);
        await WaitForDeadLetterAsync(messageId);
        long? afterItWasRemoved = await WaitForParkedMessagesAsync(0);

        // Assert
        new[] { whileTheQueueIsEmpty, whileTheMessageIsParked, afterItWasRemoved }.ShouldBe([0, 1, 0]);
    }

    /// <summary>
    /// The consumer stays attached, so without the declare on each look the parking queue would stay gone and
    /// its alert blind.
    /// </summary>
    [Fact]
    public async Task ParkingQueue_AfterSomebodyDeletedIt_ShouldComeBackAndBeCounted()
    {
        // Arrange
        await WaitUntilAttachedAsync();
        await Channel.QueueDeleteAsync(AccountEventsTopology.ErasedDeadLetterQueue);
        Guid messageId = Guid.NewGuid();

        // Act: the broker parks a message through this exchange, and refuses it until the queue is bound again
        await PublishOnceRoutedAsync(AccountEventsTopology.ErasedDeadLetterExchange, routingKey: string.Empty, messageId);

        // Assert
        (await WaitForParkedMessagesAsync(1)).ShouldBe(1);
        (await WaitForDeadLetterAsync(messageId)).ShouldBeTrue();
    }

    /// <summary>
    /// Deleting the exchange removes the binding of a queue whose consumer stays attached. The AuthSystem puts
    /// the exchange back, but only the TMS can put the binding back.
    /// </summary>
    [Fact]
    public async Task Binding_AfterSomebodyDeletedTheExchange_ShouldComeBackSoTheErasureArrives()
    {
        // Arrange
        await WaitUntilAttachedAsync();
        Guid identity = Guid.NewGuid();
        TranslatorId translatorId = await SeedTranslatorAsync(identity);
        await Channel.ExchangeDeleteAsync(AccountEvents.Exchange);
        await Channel.ExchangeDeclareAsync(AccountEvents.Exchange, ExchangeType.Topic, durable: true, autoDelete: false);

        // Act: the broker refuses the event until the queue is bound again
        await PublishOnceTheQueueIsBackAsync(JsonSerializer.Serialize(new AccountErased(identity)));

        // Assert
        Translator profile = await WaitForProfileAsync(
            translatorId, translator => translator.DisplayName.Value == Translator.ErasedDisplayName);
        profile.DisplayName.Value.ShouldBe("Usunięte konto");
    }

    [Fact]
    public async Task GetHealth_OnceTheConsumerIsAttached_ShouldReturn200()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();
        await WaitUntilAttachedAsync();

        // Act
        using HttpResponseMessage response = await client.GetAsync("/health");
        using JsonDocument report = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        report.RootElement.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == "account-events")
            .GetProperty("status").GetString().ShouldBe("Healthy");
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
        _factory.ExportedMetrics.Names.ShouldContain(AccountConsumerStatus.AttachedGaugeName);
        _factory.ExportedMetrics.Names.ShouldContain(AccountConsumerStatus.ParkedMessagesGaugeName);
    }

    /// <summary>
    /// Returns the last number read, which is the expected one unless the time ran out. <c>null</c> means that
    /// the gauge reported nothing.
    /// </summary>
    private Task<long?> WaitForParkedMessagesAsync(long expected) =>
        WaitForGaugeAsync(AccountConsumerStatus.ParkedMessagesGaugeName, expected);

    private async Task WaitUntilAttachedAsync()
    {
        long? attached = await WaitForGaugeAsync(AccountConsumerStatus.AttachedGaugeName, expected: 1);
        if (attached != 1)
        {
            throw new TimeoutException($"The consumer did not attach within {WaitLimit.TotalSeconds:0} s.");
        }
    }

    private async Task<long?> WaitForGaugeAsync(string gaugeName, long expected)
    {
        IMeterFactory meterFactory = _factory.Services.GetRequiredService<IMeterFactory>();
        DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;

        while (true)
        {
            long? value = GaugeReader.Read(meterFactory, gaugeName).SingleOrDefault()?.Value;
            if (value == expected || DateTimeOffset.UtcNow > deadline)
            {
                return value;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
    }

    private async Task PublishOnceRoutedAsync(string exchange, string routingKey, Guid messageId)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;
        BasicProperties properties = new() { MessageId = messageId.ToString(), DeliveryMode = DeliveryModes.Persistent };

        while (true)
        {
            try
            {
                await Channel.BasicPublishAsync(exchange, routingKey, mandatory: true, properties, body: "{}"u8.ToArray());
                return;
            }
            catch (PublishException) when (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }

    private async Task<TranslatorId> SeedTranslatorAsync(Guid identity)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translator translator = Translator.Create(
            IdentityId.FromValue(identity),
            DisplayName.Create("Frodo Baggins").Value,
            Email.Create("frodo@shire.me").Value,
            Now).Value;
        dbContext.Translators.Add(translator);
        await dbContext.SaveChangesAsync();

        return translator.Id;
    }

    private async Task PublishAsync(string type, string payload, Guid messageId)
    {
        BasicProperties properties = new()
        {
            MessageId = messageId.ToString(),
            Type = type,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent
        };

        // The client waits for the broker's confirmation with no limit of its own.
        await Channel.BasicPublishAsync(
                exchange: AccountEvents.Exchange,
                routingKey: AccountEvents.ErasedRoutingKey,
                mandatory: true,
                basicProperties: properties,
                body: Encoding.UTF8.GetBytes(payload))
            .AsTask()
            .WaitAsync(WaitLimit);
    }

    private async Task PublishOnceTheQueueIsBackAsync(string payload)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;

        while (true)
        {
            try
            {
                await PublishAsync(nameof(AccountErased), payload, Guid.NewGuid());
                return;
            }
            catch (PublishException) when (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }

    private async Task<Translator> WaitForProfileAsync(TranslatorId id, Func<Translator, bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;

        while (true)
        {
            using (IServiceScope scope = _factory.Services.CreateScope())
            {
                ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
                Translator translator = await dbContext.Translators.AsNoTracking().SingleAsync(row => row.Id == id);

                if (condition(translator) || DateTimeOffset.UtcNow > deadline)
                {
                    return translator;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
    }

    private async Task<bool> WaitForDeadLetterAsync(Guid messageId, TimeSpan? waitLimit = null)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + (waitLimit ?? WaitLimit);

        while (DateTimeOffset.UtcNow <= deadline)
        {
            BasicGetResult? deadLetter = await Channel.BasicGetAsync(AccountEventsTopology.ErasedDeadLetterQueue, autoAck: true);
            if (deadLetter?.BasicProperties.MessageId == messageId.ToString())
            {
                return true;
            }

            if (deadLetter is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }

        return false;
    }
}
