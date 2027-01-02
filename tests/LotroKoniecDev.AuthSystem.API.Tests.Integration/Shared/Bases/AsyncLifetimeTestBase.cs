using Bogus;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;

public abstract class AsyncLifetimeTestBase : IAsyncLifetime
{
    protected Faker Faker { get; } = new();
    protected abstract TestApiClient ApiClient { get; }

    protected AuthSystemApiFactory Factory { get; }
    protected SpyAccountConfirmationEmailSender AccountConfirmationEmailSpy { get; }
    protected SpyPasswordResetEmailSender PasswordResetEmailSpy { get; }
    protected SpyAccountDeletionEmailSender AccountDeletionEmailSpy { get; }
    protected SpyEmailChangeEmailSender EmailChangeEmailSpy { get; }
    private protected SpyMessagePublisher MessagePublisherSpy { get; }

    protected AsyncLifetimeTestBase(AuthSystemApiFactory factory)
    {
        Factory = factory;
        AccountConfirmationEmailSpy = factory.Services.GetRequiredService<SpyAccountConfirmationEmailSender>();
        PasswordResetEmailSpy = factory.Services.GetRequiredService<SpyPasswordResetEmailSender>();
        AccountDeletionEmailSpy = factory.Services.GetRequiredService<SpyAccountDeletionEmailSender>();
        EmailChangeEmailSpy = factory.Services.GetRequiredService<SpyEmailChangeEmailSender>();
        MessagePublisherSpy = factory.Services.GetRequiredService<SpyMessagePublisher>();
    }

    public virtual async Task InitializeAsync()
    {
        AccountConfirmationEmailSpy.Reset();
        PasswordResetEmailSpy.Reset();
        AccountDeletionEmailSpy.Reset();
        EmailChangeEmailSpy.Reset();
        DisarmDatabaseFailures();
        Factory.PwnedPasswords.Reset();

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        CleanerService cleaner = scope.ServiceProvider.GetRequiredService<CleanerService>();
        await cleaner.CleanAsync();

        // After the clean, so that a message of the last test is not counted as published in this one.
        MessagePublisherSpy.Reset();
    }

    /// <summary>
    /// Disarms on the way out as well: a test that fails before its armed failure fires must not hand
    /// it to the next test, and not every class in the collection derives from this base.
    /// </summary>
    public virtual Task DisposeAsync()
    {
        DisarmDatabaseFailures();
        Factory.PwnedPasswords.Reset();
        MessagePublisherSpy.Reset();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Keeps every message of this type in the outbox and lets the others through. Only the "no queue is
    /// bound" refusal does that: after any other failure the relay stops its pass, so the messages behind
    /// this one would wait too.
    /// </summary>
    private protected void HoldMessages(string type) =>
        MessagePublisherSpy.FailWhen = message => message.Type == type
            ? new MessageNotRoutedException(message.Exchange, message.RoutingKey)
            : null;

    /// <summary>
    /// Wakes the relay too, because after a refusal it sleeps for 30 seconds or more.
    /// </summary>
    private protected void ReleaseMessages()
    {
        MessagePublisherSpy.FailWhen = null;
        Factory.Services.GetRequiredService<OutboxSignal>().Notify();
    }

    private void DisarmDatabaseFailures()
    {
        Factory.DbCommandFailures.Disarm();
        Factory.DbCommitFailures.Disarm();
    }
}
