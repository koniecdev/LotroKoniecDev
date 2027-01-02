using Bogus;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.EmailConfirmation;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;

internal static class UserFactory
{
    private const string DefaultPassword = "TestPass1!";

    public static TestAccount GenerateRandomAccount(Faker faker, string? password = null) => new(
        // Faker.Internet.UserName() produces dots and underscores, which ADR-0022 forbids: letters and
        // digits only.
        faker.Random.AlphaNumeric(16),
        GenerateUniqueEmail(faker),
        password ?? DefaultPassword);

    /// <summary>
    /// Mail budgets key on the inbox and outlive the database reset (ADR-0057), and a late mail can reach the
    /// spies after their reset (#950), so two tests must never share an address.
    /// </summary>
    public static string GenerateUniqueEmail(Faker faker) =>
        faker.Internet.Email(uniqueSuffix: Guid.CreateVersion7().ToString("N"));

    public static async Task<IdentityId> RegisterRandomUserAsync(
        TestApiClient apiClient,
        Faker faker,
        string? password = null)
    {
        (_, IdentityId identityId) = await RegisterRandomUserWithRequestAsync(apiClient, faker, password);
        return identityId;
    }

    /// <summary>
    /// A confirmed account, as the page behind the mailed link makes it. The way to that page has its own
    /// tests, so this one starts at the link and sends no mail.
    /// </summary>
    public static async Task<(TestAccount Account, IdentityId IdentityId)> RegisterRandomUserWithRequestAsync(
        TestApiClient apiClient,
        Faker faker,
        string? password = null)
    {
        TestAccount account = GenerateRandomAccount(faker, password);
        IdentityId identityId = await RegisterAsync(apiClient, account);
        return (account, identityId);
    }

    /// <inheritdoc cref="RegisterRandomUserWithRequestAsync"/>
    public static async Task<IdentityId> RegisterAsync(TestApiClient apiClient, TestAccount account)
    {
        await using AsyncServiceScope scope = apiClient.Services.CreateAsyncScope();
        RegistrationLinkTokens tokens = scope.ServiceProvider.GetRequiredService<RegistrationLinkTokens>();
        ICommandHandler<CompleteRegistration.Command, Result> handler =
            scope.ServiceProvider.GetRequiredService<ICommandHandler<CompleteRegistration.Command, Result>>();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        string token = tokens.Create(account.Email, DateTimeOffset.UtcNow);
        Result result = await handler.Handle(
            new CompleteRegistration.Command(token, account.Username, account.Password),
            CancellationToken.None);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Could not create the test account '{account.Email}': {result.Error.Code} {result.Error.Message}");
        }

        ApplicationUser user = await userManager.FindByEmailAsync(account.Email)
                               ?? throw new InvalidOperationException($"Test account '{account.Email}' was not found.");
        return IdentityId.Create(user.Id);
    }

    public static async Task<(TestAccount Account, IdentityId IdentityId)> RegisterRandomUserUnconfirmedAsync(
        TestApiClient apiClient,
        Faker faker,
        SpyAccountConfirmationEmailSender accountConfirmationEmailSpy,
        string? password = null)
    {
        TestAccount account = GenerateRandomAccount(faker, password);
        IdentityId identityId = await RegisterUnconfirmedAsync(apiClient, accountConfirmationEmailSpy, account);
        return (account, identityId);
    }

    /// <summary>
    /// An account as releases before #1151 left it: not confirmed, with its activation mail in the outbox.
    /// Nothing in the app makes one any more, so this writes both by hand, in one transaction as they did.
    /// </summary>
    public static async Task<IdentityId> RegisterUnconfirmedAsync(
        TestApiClient apiClient,
        SpyAccountConfirmationEmailSender accountConfirmationEmailSpy,
        TestAccount account)
    {
        await using AsyncServiceScope scope = apiClient.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        OutboxWriter outboxWriter = scope.ServiceProvider.GetRequiredService<OutboxWriter>();

        ApplicationUser user = new()
        {
            UserName = account.Username,
            Email = account.Email,
            PrivacyPolicyAccepted = true,
            PrivacyPolicyAcceptedDate = DateTimeOffset.UtcNow,
            TermsOfServiceAccepted = true,
            TermsOfServiceAcceptedDate = DateTimeOffset.UtcNow
        };

        IExecutionStrategy executionStrategy = db.Database.CreateExecutionStrategy();
        await executionStrategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();

            EnsureSucceeded(await userManager.CreateAsync(user, account.Password), account);
            EnsureSucceeded(await userManager.AddToRoleAsync(user, AuthConstants.Roles.Translator), account);
            outboxWriter.Enqueue(new EmailConfirmationRequested(user.Id));
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        });

        await accountConfirmationEmailSpy.WaitForCaptureAsync(account.Email);

        return IdentityId.Create(user.Id);
    }

    public static async Task ConfirmEmailAsync(
        TestApiClient apiClient,
        SpyAccountConfirmationEmailSender accountConfirmationEmailSpy,
        string email)
    {
        await accountConfirmationEmailSpy.WaitForCaptureAsync(email);

        string? token = accountConfirmationEmailSpy.LastConfirmationTokenSentTo(email);
        token.ShouldNotBeNullOrEmpty("Expected email confirmation spy to have captured a token.");

        ConfirmEmailRequest confirmRequest = new(email, token);

        HttpResponseMessage confirmResponse = await apiClient.Http.PostAsJsonAsync(
            new Uri("auth/confirm-email", UriKind.Relative), confirmRequest);

        await confirmResponse.EnsureSuccessWithDetailsAsync();
        confirmResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static void EnsureSucceeded(IdentityResult result, TestAccount account)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not create the test account '{account.Email}': "
                + string.Join(", ", result.Errors.Select(error => error.Description)));
        }
    }
}
