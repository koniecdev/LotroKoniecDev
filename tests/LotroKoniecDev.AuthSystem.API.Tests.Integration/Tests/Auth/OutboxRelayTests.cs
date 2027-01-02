using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Outbox;
using LotroKoniecDev.SharedKernel.IntegrationEvents;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// The signal-driven relay against the real host. There is no poll interval to lean on (ADR-0035), so every
/// test waits on database state, never on time.
/// </summary>
public sealed class OutboxRelayTests : EndpointsTestBase
{
    private static readonly TimeSpan RelayReactionTimeout = TimeSpan.FromSeconds(15);

    public OutboxRelayTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    [Fact]
    public async Task Relay_ShouldPublishAndMarkProcessed_WhenATransactionWithARowCommits()
    {
        // Arrange & Act: the helper commits an account and its outbox row in one transaction
        (TestAccount _, IdentityId identityId) = await UserFactory.RegisterRandomUserUnconfirmedAsync(
            ApiClient, Faker, AccountConfirmationEmailSpy);

        // Assert
        OutboxMessage? message = await WaitForOutboxRowAsync(
            row => row.Payload.Contains(identityId.Value.ToString(), StringComparison.OrdinalIgnoreCase)
                   && row.ProcessedOn != null);

        message.ShouldNotBeNull();
        message.IsProcessed().ShouldBeTrue();
        message.Attempts.ShouldBe(0);
        message.LastError.ShouldBeNull();

        SpyMessagePublisher.PublishedMessage published = MessagePublisherSpy.Published
            .ShouldHaveSingleItem();
        published.MessageId.ShouldBe(message.Id);
        published.RoutingKey.ShouldBe(RabbitMqTopology.EmailConfirmationRoutingKey);
        published.Type.ShouldBe(nameof(EmailConfirmationRequested));
        published.Payload.ShouldBe(message.Payload);
    }

    [Fact]
    public async Task Relay_ShouldMarkFailedAndRetainRow_WhenBrokerRefusesPublish()
    {
        // Arrange
        MessagePublisherSpy.FailWith = new InvalidOperationException("broker down");

        // Act: the save of the row wakes the relay (#781)
        Guid messageId = await InsertOutboxRowAsync(nameof(EmailConfirmationRequested));

        // Assert: the row survives the refusal, carrying the failure diagnostics
        OutboxMessage? failed = await WaitForOutboxRowAsync(
            row => row.Id == messageId && row.Attempts > 0);

        failed.ShouldNotBeNull();
        failed.IsProcessed().ShouldBeFalse();
        failed.LastError.ShouldBe("broker down");

        // Act again: the broker works, and a new signal retries the same row.
        MessagePublisherSpy.FailWith = null;
        NotifyRelay();

        OutboxMessage? recovered = await WaitForOutboxRowAsync(
            row => row.Id == messageId && row.ProcessedOn != null);

        recovered.ShouldNotBeNull();
        recovered.IsProcessed().ShouldBeTrue();
        MessagePublisherSpy.Published.ShouldContain(published => published.MessageId == messageId);
    }

    /// <summary>
    /// The address in this message has no account id next to it, so no erasure could find it later. It goes
    /// in the save that marks the row sent, and the broker still gets the whole message (ADR-0093).
    /// </summary>
    [Fact]
    public async Task Relay_ShouldCutThePayloadOnlyOnceItIsSent_WhenTheMessageIsARegistration()
    {
        // Arrange
        string payload = JsonSerializer.Serialize(
            new RegistrationRequested(UserFactory.GenerateUniqueEmail(Faker), DateTimeOffset.UtcNow));
        MessagePublisherSpy.FailWith = new InvalidOperationException("broker down");

        // Act
        Guid messageId = await InsertOutboxRowAsync(nameof(RegistrationRequested), payload);
        OutboxMessage? refused = await WaitForOutboxRowAsync(row => row.Id == messageId && row.Attempts > 0);

        MessagePublisherSpy.FailWith = null;
        NotifyRelay();
        OutboxMessage? sent = await WaitForOutboxRowAsync(row => row.Id == messageId && row.ProcessedOn != null);

        // Assert
        refused.ShouldNotBeNull();
        refused.Payload.ShouldBe(payload);
        sent.ShouldNotBeNull();
        sent.Payload.ShouldBe("{}");
        MessagePublisherSpy.Published.ShouldHaveSingleItem().Payload.ShouldBe(payload);
    }

    /// <summary>
    /// Nothing writes this message since #1151. A row that the release before it left in the outbox must
    /// still reach the owner of the address (ADR-0093 §8).
    /// </summary>
    [Fact]
    public async Task Relay_ShouldStillMailTheNotice_WhenAnOlderReleaseQueuedIt()
    {
        // Arrange
        (TestAccount owner, IdentityId ownerId) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);

        // Act
        await InsertOutboxRowAsync(
            nameof(RegistrationAttemptedOnExistingAccount),
            JsonSerializer.Serialize(new RegistrationAttemptedOnExistingAccount(ownerId.Value, owner.Email)));

        // Assert
        await AccountConfirmationEmailSpy.WaitForRegistrationAttemptedCaptureAsync(owner.Email);
        AccountConfirmationEmailSpy.RegistrationAttemptedNoticeCountTo(owner.Email).ShouldBe(1);
    }

    [Fact]
    public async Task Relay_ShouldStillPublishANewRow_WhenMoreThanABatchOfOlderRowsKeepsFailing()
    {
        // Arrange: more AccountErased rows than one batch, all refused because no TMS queue is bound yet
        // (ADR-0065). They are older, so they fill every batch from the front.
        HoldMessages(nameof(AccountErased));
        await InsertOlderAccountErasedRowsAsync(count: 101);

        // Act
        (TestAccount _, IdentityId identityId) = await UserFactory.RegisterRandomUserUnconfirmedAsync(
            ApiClient, Faker, AccountConfirmationEmailSpy);

        // Assert
        OutboxMessage? confirmation = await WaitForOutboxRowAsync(
            row => row.Type == nameof(EmailConfirmationRequested)
                   && row.Payload.Contains(identityId.Value.ToString(), StringComparison.OrdinalIgnoreCase)
                   && row.ProcessedOn != null);
        confirmation.ShouldNotBeNull();
    }

    [Fact]
    public async Task Relay_ShouldStopThePassAtTheFirstFailure_WhenTheBrokerIsDown()
    {
        // Arrange: a broker that is down refuses every row the same way, so trying the whole backlog
        // would only cost one attempt and one save per row.
        MessagePublisherSpy.FailWith = new InvalidOperationException("broker down");

        // Act: the save of each row wakes the relay (#781)
        Guid[] rowIds =
        [
            await InsertOutboxRowAsync(nameof(EmailConfirmationRequested)),
            await InsertOutboxRowAsync(nameof(EmailConfirmationRequested)),
            await InsertOutboxRowAsync(nameof(EmailConfirmationRequested))
        ];
        OutboxMessage? firstFailure = await WaitForOutboxRowAsync(row => rowIds.Contains(row.Id) && row.Attempts > 0);
        await Task.Delay(TimeSpan.FromSeconds(1));

        // Assert: every pass starts at the oldest row and stops at its failure, so the other rows were
        // never tried.
        firstFailure.ShouldNotBeNull();
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        int tried = await db.OutboxMessages.CountAsync(row => rowIds.Contains(row.Id) && row.Attempts > 0);
        tried.ShouldBe(1);
    }

    [Fact]
    public async Task Relay_ShouldMarkFailedWithoutPublishing_WhenTypeHasNoRoutingKey()
    {
        // Arrange & Act: the save of the row wakes the relay (#781)
        Guid messageId = await InsertOutboxRowAsync("TypeNobodyMapped");

        // Assert
        OutboxMessage? unroutable = await WaitForOutboxRowAsync(
            row => row.Id == messageId && row.Attempts > 0);

        unroutable.ShouldNotBeNull();
        unroutable.IsProcessed().ShouldBeFalse();
        unroutable.LastError.ShouldNotBeNull();
        unroutable.LastError.ShouldContain("No routing key");
        MessagePublisherSpy.Published.ShouldBeEmpty();
    }

    private void NotifyRelay()
    {
        Factory.Services.GetRequiredService<OutboxSignal>().Notify();
    }

    private async Task InsertOlderAccountErasedRowsAsync(int count)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        for (int index = 0; index < count; index++)
        {
            db.OutboxMessages.Add(OutboxMessage.Create(
                type: nameof(AccountErased),
                payload: JsonSerializer.Serialize(new AccountErased(Guid.CreateVersion7())),
                occurredOn: DateTimeOffset.UtcNow.AddHours(-1).AddSeconds(index)));
        }

        await db.SaveChangesAsync();
    }

    private async Task<Guid> InsertOutboxRowAsync(string type, string? payload = null)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        OutboxMessage message = OutboxMessage.Create(
            type: type,
            payload: payload ?? $$"""{"UserId":"{{Guid.CreateVersion7()}}"}""",
            occurredOn: DateTimeOffset.UtcNow);

        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();

        return message.Id;
    }

    /// <summary>
    /// Returns the latest read, or null; the assertions stay in the test.
    /// </summary>
    private async Task<OutboxMessage?> WaitForOutboxRowAsync(Func<OutboxMessage, bool> predicate)
    {
        using CancellationTokenSource timeout = new(RelayReactionTimeout);

        while (true)
        {
            await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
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
}
