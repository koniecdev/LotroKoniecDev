using System.Collections;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using LotroKoniecDev.AuthSystem.Persistence.Outbox;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using RabbitMQ.Client;
using Xunit.Abstractions;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Messaging;

/// <summary>
/// The password-reset parts of the pipeline with a real broker (ADR-0038). The tests follow
/// <see cref="EmailConfirmationPipelineTests"/> where the machinery is the same, and add: the token is made
/// at delivery, never appears in an outbox row or a parked message, and really resets the password.
/// </summary>
public sealed class PasswordResetPipelineTests : IClassFixture<BrokeredAuthSystemApiFactory>, IAsyncLifetime
{
    private static readonly TimeSpan DeliveryTimeout = RabbitMqBrokerFixture.WaitLimit;
    private static readonly TimeSpan EmptyQueueGrace = TimeSpan.FromSeconds(2);

    private readonly BrokeredAuthSystemApiFactory _factory;
    private readonly TestApiClient _apiClient;
    private readonly SpyAccountConfirmationEmailSender _confirmationEmailSpy;
    private readonly SpyPasswordResetEmailSender _passwordResetEmailSpy;
    private readonly ITestOutputHelper _output;
    private readonly Bogus.Faker _faker = new();

    public PasswordResetPipelineTests(BrokeredAuthSystemApiFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
        _confirmationEmailSpy = factory.Services.GetRequiredService<SpyAccountConfirmationEmailSender>();
        _passwordResetEmailSpy = factory.Services.GetRequiredService<SpyPasswordResetEmailSender>();

        JsonSerializerOptions jsonSerializerOptions =
            factory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        _apiClient = new TestApiClient(factory.CreateClient(), jsonSerializerOptions);
    }

    public async Task InitializeAsync()
    {
        _confirmationEmailSpy.Reset();
        _passwordResetEmailSpy.Reset();

        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        CleanerService cleaner = scope.ServiceProvider.GetRequiredService<CleanerService>();
        await cleaner.CleanAsync();

        // A test that ended with failed publishes leaves the relay in a long pause. With no row left, this pass
        // is clean, and the pauses start again from the shortest.
        _factory.Services.GetRequiredService<OutboxSignal>().Notify();

        // The consumer declares the topology on startup, but the first test may get here first, and a
        // purge of a missing queue fails. Declaring it again is safe (DeadLetterTopologyTests).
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
    public async Task Pipeline_ShouldDeliverAResetEmailWhoseTokenWorks_WhenForgotPasswordCommits()
    {
        // Arrange: a confirmed account, so the only pipeline traffic left is the reset e-mail
        (RegisterRequest request, IdentityId identityId) = await UserFactory.RegisterRandomUserWithRequestAsync(
            _apiClient, _faker, _confirmationEmailSpy);

        // Act: forgot-password is the user-facing trigger of the whole pipeline
        HttpResponseMessage forgotResponse = await _apiClient.Http.PostAsJsonAsync(
            new Uri("auth/forgot-password", UriKind.Relative), new ForgotPasswordRequest(request.Email));
        forgotResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        await _passwordResetEmailSpy.WaitForCaptureAsync(request.Email, DeliveryTimeout);

        // Assert: the e-mail went out once, to the registered address, with a usable token
        string resetToken = _passwordResetEmailSpy.ResetEmailsTo(request.Email).ShouldHaveSingleItem().ResetToken;
        resetToken.ShouldNotBeNullOrWhiteSpace();

        // The delivered token really resets the password, so a token made at delivery works.
        HttpResponseMessage resetResponse = await _apiClient.Http.PostAsJsonAsync(
            new Uri("auth/reset-password", UriKind.Relative),
            new ResetPasswordRequest(request.Email, resetToken, "NewPass99!"));
        resetResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        // The outbox row was published and marked on the first attempt, and it carries the user id and
        // nothing else: a reset token must never sit in an outbox row (ADR-0038 decision 2).
        OutboxMessage? outboxRow = await OutboxAssertions.WaitForOutboxRowAsync(
            _factory,
            row => row.Type == nameof(PasswordResetRequested) && row.ProcessedOn != null,
            DeliveryTimeout);
        outboxRow.ShouldNotBeNull();
        outboxRow.Attempts.ShouldBe(0);
        outboxRow.LastError.ShouldBeNull();
        PasswordResetRequested payload = JsonSerializer.Deserialize<PasswordResetRequested>(outboxRow.Payload)
            .ShouldNotBeNull();
        payload.IdentityUserId.ShouldBe(identityId.Value);
        outboxRow.Payload.ShouldNotContain(resetToken);

        // The delivery was recorded for deduplication, a moment after the mail went out, and nothing was
        // left on the broker
        (await OutboxAssertions.WaitForInboxRowsAsync(_factory, outboxRow.Id, DeliveryTimeout)).ShouldBe(1);
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailQueue, EmptyQueueGrace)).ShouldBeNull();
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, EmptyQueueGrace)).ShouldBeNull();
    }

    [Fact]
    public async Task Consumer_ShouldAckWithoutSecondEmail_WhenTheSameMessageIdIsDeliveredAgain()
    {
        // Arrange: a fully delivered reset request, then its exact wire message published again (the
        // relay's crash window: published but not yet marked processed, so published again later)
        (RegisterRequest request, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            _apiClient, _faker, _confirmationEmailSpy);
        HttpResponseMessage forgotResponse = await _apiClient.Http.PostAsJsonAsync(
            new Uri("auth/forgot-password", UriKind.Relative), new ForgotPasswordRequest(request.Email));
        forgotResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        await _passwordResetEmailSpy.WaitForCaptureAsync(request.Email, DeliveryTimeout);
        OutboxMessage? outboxRow = await OutboxAssertions.WaitForOutboxRowAsync(
            _factory,
            row => row.Type == nameof(PasswordResetRequested) && row.ProcessedOn != null,
            DeliveryTimeout);
        outboxRow.ShouldNotBeNull();
        int sendsAfterFirstDelivery = _passwordResetEmailSpy.ResetEmailsTo(request.Email).Count;

        // Act: same payload, same type, same message id, over the real wire
        IMessagePublisher publisher = _factory.Services.GetRequiredService<IMessagePublisher>();
        await publisher.PublishWhenReachableAsync(
            RabbitMqTopology.EmailsExchange,
            RabbitMqTopology.PasswordResetRoutingKey,
            outboxRow.Type,
            outboxRow.Payload,
            outboxRow.Id);

        // Assert: the duplicate is consumed (queue drains), acked (no parking) and suppressed
        (await WaitUntilQueueEmptyAsync(RabbitMqTopology.EmailQueue, DeliveryTimeout))
            .ShouldBeTrue("the duplicate was never taken from the queue");
        await Task.Delay(TimeSpan.FromSeconds(1));
        _passwordResetEmailSpy.ResetEmailsTo(request.Email).Count.ShouldBe(sendsAfterFirstDelivery);
        (await OutboxAssertions.CountInboxRowsAsync(_factory, outboxRow.Id)).ShouldBe(1);
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, EmptyQueueGrace)).ShouldBeNull();
    }

    [Theory]
    [InlineData("this is not json at all")]
    [InlineData("{}")]
    [InlineData("""{"IdentityUserId":"not-a-guid"}""")]
    public async Task Consumer_ShouldParkDeliveryInDeadLetterQueue_WhenThePayloadIsPoison(string poisonPayload)
    {
        // Act: a valid message id and the registered reset type, so the reject decision can only
        // come from the payload
        Guid messageId = Guid.CreateVersion7();
        IMessagePublisher publisher = _factory.Services.GetRequiredService<IMessagePublisher>();
        await publisher.PublishWhenReachableAsync(
            RabbitMqTopology.EmailsExchange,
            RabbitMqTopology.PasswordResetRoutingKey,
            nameof(PasswordResetRequested),
            poisonPayload,
            messageId);

        // Assert: parked on first sight, no e-mail, no dedup record
        BasicGetResult dead =
            (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, DeliveryTimeout)).ShouldNotBeNull();
        Encoding.UTF8.GetString(dead.Body.ToArray()).ShouldBe(poisonPayload);
        FirstDeathReason(dead.BasicProperties).ShouldBe("rejected");
        _passwordResetEmailSpy.ResetEmailCountToAnyInbox.ShouldBe(0);
        (await OutboxAssertions.CountInboxRowsAsync(_factory, messageId)).ShouldBe(0);
    }

    [Fact]
    public async Task Consumer_ShouldAckWithoutEmailAndWithoutParking_WhenTheUserNoLongerExists()
    {
        // Act: a payload whose user id matches no account (requested, then erased): redelivery
        // could never change the outcome, so the ack-and-record contract applies, not the DLQ
        Guid messageId = Guid.CreateVersion7();
        string payload = JsonSerializer.Serialize(new PasswordResetRequested(Guid.CreateVersion7()));
        IMessagePublisher publisher = _factory.Services.GetRequiredService<IMessagePublisher>();
        await publisher.PublishWhenReachableAsync(
            RabbitMqTopology.EmailsExchange,
            RabbitMqTopology.PasswordResetRoutingKey,
            nameof(PasswordResetRequested),
            payload,
            messageId);

        // Assert: the inbox record doubles as the "consumer finished" signal
        int inboxRows = await OutboxAssertions.WaitForInboxRowsAsync(_factory, messageId, DeliveryTimeout);
        inboxRows.ShouldBe(1);
        _passwordResetEmailSpy.ResetEmailCountToAnyInbox.ShouldBe(0);
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailQueue, EmptyQueueGrace)).ShouldBeNull();
        (await GetWithinTimeoutAsync(RabbitMqTopology.EmailDeadLetterQueue, EmptyQueueGrace)).ShouldBeNull();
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
