using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Account;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.EmailConfirmation;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.RateLimiting;

/// <summary>
/// Every flow that mails a typed address, driven with <c>+tag</c> and dot spellings of one Gmail inbox,
/// which must share one budget per flow (#835, ADR-0057). The limiter middleware is off on the Testing
/// host, so only a budget taken in the handler can refuse a request here.
/// </summary>
public sealed partial class MailboxBudgetTests : EndpointsTestBase
{
    private const string Password = "TestPass1!";
    private const string RegistrationThrottledErrorCode = "Auth.RegistrationMailboxThrottled";
    private const string EmailChangeThrottledErrorCode = "Auth.EmailChangeRecipientThrottled";

    private static readonly Uri RegisterEndpoint = new("auth/register", UriKind.Relative);
    private static readonly Uri RegisterPage = new("/Account/Register", UriKind.Relative);
    private static readonly Uri ForgotPasswordEndpoint = new("auth/forgot-password", UriKind.Relative);
    private static readonly Uri ForgotPasswordPage = new("/Account/ForgotPassword", UriKind.Relative);
    private static readonly Uri ResendConfirmationEndpoint = new("auth/resend-email-confirmation", UriKind.Relative);
    private static readonly Uri ChangeEmailEndpoint = new("auth/account/change-email", UriKind.Relative);

    public MailboxBudgetTests(AuthSystemApiFactory appFactory) : base(appFactory)
    {
    }

    [Fact]
    public async Task Register_ShouldRefuseWithTooManyRequests_OnceSpellingsOfOneInboxSpendTheBudget()
    {
        // Arrange
        GmailInbox inbox = GmailInbox.New();
        string[] spellings = [inbox.Tagged("1"), inbox.Dotted, inbox.OnGoogleMail];
        spellings.Length.ShouldBe(AccountBudgets.RegistrationPermitLimit);

        foreach (string spelling in spellings)
        {
            using HttpResponseMessage created = await RegisterAsync(spelling);
            created.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        // Act
        using HttpResponseMessage refused = await RegisterAsync(inbox.Tagged("2"));

        // Assert: refused before the mail is queued
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ReadErrorCodeAsync(refused)).ShouldBe(RegistrationThrottledErrorCode);
        (await CountOutboxRowsAsync(nameof(RegistrationRequested))).ShouldBe(spellings.Length);
    }

    /// <summary>
    /// A taken address spends the same budget as a free one (#860), so a spent budget answers the same
    /// either way.
    /// </summary>
    [Fact]
    public async Task Register_ShouldSpendTheSameBudget_WhetherTheAddressIsFreeOrTaken()
    {
        // Arrange
        GmailInbox inbox = GmailInbox.New();
        await UserFactory.RegisterAsync(
            ApiClient, UserFactory.GenerateRandomAccount(Faker, Password) with { Email = inbox.Plain });

        for (int i = 0; i < AccountBudgets.RegistrationPermitLimit; i++)
        {
            using HttpResponseMessage onTheTakenAddress = await RegisterAsync(inbox.Plain);
            onTheTakenAddress.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        // Act
        using HttpResponseMessage taken = await RegisterAsync(inbox.Plain);
        using HttpResponseMessage free = await RegisterAsync(inbox.Tagged("later"));

        // Assert
        taken.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        free.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ReadErrorCodeAsync(taken)).ShouldBe(RegistrationThrottledErrorCode);
        (await ReadErrorCodeAsync(free)).ShouldBe(RegistrationThrottledErrorCode);
        (await CountOutboxRowsAsync(nameof(RegistrationRequested))).ShouldBe(AccountBudgets.RegistrationPermitLimit);
    }

    [Fact]
    public async Task Register_ShouldNotSpendTheBudget_WhenTheRequestIsRefused()
    {
        // Arrange
        RegisterRequest good = new(
            GmailInbox.New().Plain, AcceptedPrivacyPolicy: true, AcceptedTermsOfService: true);
        for (int i = 0; i < AccountBudgets.RegistrationPermitLimit; i++)
        {
            using HttpResponseMessage refused = await ApiClient.Http.PostAsJsonAsync(
                RegisterEndpoint, good with { AcceptedTermsOfService = false });
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        // Act
        using HttpResponseMessage accepted = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, good);

        // Assert
        accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    /// <summary>
    /// The runbook sends the operator to this line for a person whose sign-up mail never came. It is the only
    /// line the anonymous form writes, so the typed address must stay masked in it.
    /// </summary>
    [Fact]
    public async Task Register_ShouldLogAWarningWithTheMaskedAddress_WhenTheInboxBudgetIsSpent()
    {
        // Arrange
        string email = GmailInbox.New().Plain;
        RegisterRequest request = new(email, AcceptedPrivacyPolicy: true, AcceptedTermsOfService: true);
        using CapturingLoggerFactory log = new();
        await using WebApplicationFactory<Program> host = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                // A second relay on this database could take a row another test waits for.
                AuthSystemApiFactory.RemoveHostedService<OutboxRelay>(services);
                services.AddSingleton<ILoggerFactory>(log);
            }));
        using HttpClient client = host.CreateClient();
        AccountStateFactory.SpendRegistrationBudget(host.Services, email);

        // Act
        using HttpResponseMessage refused = await client.PostAsJsonAsync(RegisterEndpoint, request);

        // Assert
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        CapturingLoggerFactory.LogEntry entry = log.Entries
            .Where(entry => entry.EventId.Id == EventIds.RegisterMailboxThrottled)
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldNotContain(email);
        entry.Message.ShouldContain("i***@gmail.com");
    }

    [Fact]
    public async Task RegisterPage_ShouldExplainTheRefusalInPolish_WhenTheInboxBudgetIsSpent()
    {
        // Arrange: the page and the endpoint share the handler, so they share the budget too
        GmailInbox inbox = GmailInbox.New();
        for (int i = 0; i < AccountBudgets.RegistrationPermitLimit; i++)
        {
            using HttpResponseMessage created = await RegisterAsync(inbox.Tagged($"api{i}"));
            created.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        Dictionary<string, string> form = new()
        {
            ["Email"] = inbox.Dotted,
            ["AcceptedPrivacyPolicy"] = "true",
            ["AcceptedTermsOfService"] = "true"
        };

        // Act
        using HttpResponseMessage refused = await PostToPageAsync(RegisterPage, form);

        // Assert
        refused.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        html.ShouldContain("Na tę skrzynkę pocztową było ostatnio zbyt wiele prób rejestracji");
        (await CountOutboxRowsAsync(nameof(RegistrationRequested))).ShouldBe(AccountBudgets.RegistrationPermitLimit);
    }

    [Fact]
    public async Task ResendConfirmation_ShouldShareOneBudget_BetweenUnconfirmedAccountsAtSpellingsOfOneInbox()
    {
        // Arrange: two accounts a stranger registered at spellings of one inbox must not bring two budgets
        GmailInbox inbox = GmailInbox.New();
        string[] accounts = [inbox.Tagged("a"), inbox.Dotted];
        foreach (string account in accounts)
        {
            await RegisterUnconfirmedAsync(account);
        }

        AccountConfirmationEmailSpy.Reset();

        // Act: one more than the budget, alternating between the two accounts
        for (int i = 0; i < AccountBudgets.EmailConfirmationResendPermitLimit + 1; i++)
        {
            using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
                ResendConfirmationEndpoint, new ResendEmailConfirmationRequest(accounts[i % accounts.Length]));
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Assert
        accounts.Sum(account => AccountConfirmationEmailSpy.ConfirmationEmailsTo(account).Count)
            .ShouldBe(AccountBudgets.EmailConfirmationResendPermitLimit);
    }

    [Fact]
    public async Task ForgotPassword_ShouldShareOneBudget_BetweenUnconfirmedAccountsAtSpellingsOfOneInbox()
    {
        // Arrange
        GmailInbox inbox = GmailInbox.New();
        string[] accounts = [inbox.Tagged("a"), inbox.Dotted, inbox.OnGoogleMail];
        foreach (string account in accounts)
        {
            await RegisterUnconfirmedAsync(account);
        }

        // Act: one more than the budget, spread across the three accounts
        for (int i = 0; i < AccountBudgets.PasswordResetPermitLimit + 1; i++)
        {
            using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
                ForgotPasswordEndpoint, new ForgotPasswordRequest(accounts[i % accounts.Length]));
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Assert
        (await CountOutboxRowsAsync(nameof(PasswordResetRequested))).ShouldBe(AccountBudgets.PasswordResetPermitLimit);
    }

    [Fact]
    public async Task ForgotPassword_ShouldKeepTheOwnersBudget_WhenAStrangersAccountAtHerInboxSpendsItsOwn()
    {
        // Arrange: a stranger's +tag account at Anna's inbox stays unconfirmed, because its link goes to
        // Anna. Its reset mails cannot reset Anna's password, so they must not use up her budget (ADR-0057).
        GmailInbox inbox = GmailInbox.New();
        await RegisterUnconfirmedAsync(inbox.Plain);
        await UserFactory.ConfirmEmailAsync(ApiClient, AccountConfirmationEmailSpy, inbox.Plain);
        await RegisterUnconfirmedAsync(inbox.Tagged("stranger"));

        for (int i = 0; i < AccountBudgets.PasswordResetPermitLimit + 1; i++)
        {
            using HttpResponseMessage flood = await ApiClient.Http.PostAsJsonAsync(
                ForgotPasswordEndpoint, new ForgotPasswordRequest(inbox.Tagged("stranger")));
            flood.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        int rowsAfterFlood = await CountOutboxRowsAsync(nameof(PasswordResetRequested));

        // Act
        for (int i = 0; i < AccountBudgets.PasswordResetPermitLimit; i++)
        {
            using HttpResponseMessage own = await ApiClient.Http.PostAsJsonAsync(
                ForgotPasswordEndpoint, new ForgotPasswordRequest(inbox.Plain));
            own.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Assert
        rowsAfterFlood.ShouldBe(AccountBudgets.PasswordResetPermitLimit);
        (await CountOutboxRowsAsync(nameof(PasswordResetRequested)))
            .ShouldBe(rowsAfterFlood + AccountBudgets.PasswordResetPermitLimit);
    }

    [Fact]
    public async Task ForgotPasswordPage_ShouldKeepTheOwnersBudget_WhenAStrangersAccountAtHerInboxSpendsItsOwn()
    {
        // Arrange: the page does not go through the endpoint's handler, and it is the door real users use
        GmailInbox inbox = GmailInbox.New();
        await RegisterUnconfirmedAsync(inbox.Plain);
        await UserFactory.ConfirmEmailAsync(ApiClient, AccountConfirmationEmailSpy, inbox.Plain);
        await RegisterUnconfirmedAsync(inbox.Tagged("stranger"));

        for (int i = 0; i < AccountBudgets.PasswordResetPermitLimit + 1; i++)
        {
            using HttpResponseMessage flood = await PostToPageAsync(
                ForgotPasswordPage, new Dictionary<string, string> { ["Email"] = inbox.Tagged("stranger") });
            flood.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        int rowsAfterFlood = await CountOutboxRowsAsync(nameof(PasswordResetRequested));

        // Act
        for (int i = 0; i < AccountBudgets.PasswordResetPermitLimit; i++)
        {
            using HttpResponseMessage own = await PostToPageAsync(
                ForgotPasswordPage, new Dictionary<string, string> { ["Email"] = inbox.Plain });
            own.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Assert
        rowsAfterFlood.ShouldBe(AccountBudgets.PasswordResetPermitLimit);
        (await CountOutboxRowsAsync(nameof(PasswordResetRequested)))
            .ShouldBe(rowsAfterFlood + AccountBudgets.PasswordResetPermitLimit);
    }

    [Fact]
    public async Task RequestEmailChange_ShouldCountEverySpellingOfTheNewInboxAgainstOneBudget()
    {
        // Arrange
        (TestAccount requester, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);
        string accessToken = await GetAccessTokenAsync(requester.Email, Password);

        GmailInbox inbox = GmailInbox.New();
        string[] spellings = [inbox.Tagged("1"), inbox.Dotted, inbox.OnGoogleMail];
        spellings.Length.ShouldBe(AccountBudgets.EmailChangeRecipientPermitLimit);

        foreach (string spelling in spellings)
        {
            using HttpResponseMessage spend = await RequestEmailChangeAsync(accessToken, spelling);
            spend.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Act
        using HttpResponseMessage refused = await RequestEmailChangeAsync(accessToken, inbox.Plain);

        // Assert
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ReadErrorCodeAsync(refused)).ShouldBe(EmailChangeThrottledErrorCode);
        (await CountOutboxRowsAsync(nameof(EmailChangeRequested))).ShouldBe(spellings.Length);
    }

    private async Task<HttpResponseMessage> RegisterAsync(string email) =>
        await ApiClient.Http.PostAsJsonAsync(
            RegisterEndpoint,
            new RegisterRequest(email, AcceptedPrivacyPolicy: true, AcceptedTermsOfService: true));

    private async Task RegisterUnconfirmedAsync(string email) =>
        await UserFactory.RegisterUnconfirmedAsync(
            ApiClient,
            AccountConfirmationEmailSpy,
            UserFactory.GenerateRandomAccount(Faker, Password) with { Email = email });

    private async Task<HttpResponseMessage> RequestEmailChangeAsync(string accessToken, string newEmail)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, ChangeEmailEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = JsonContent.Create(new ChangeEmailRequest(newEmail, Password));

        return await ApiClient.Http.SendAsync(request);
    }

    private async Task<HttpResponseMessage> PostToPageAsync(Uri page, Dictionary<string, string> formFields)
    {
        using HttpResponseMessage pageResponse = await ApiClient.Http.GetAsync(page);
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await pageResponse.Content.ReadAsStringAsync();
        Match match = AntiForgeryTokenRegex().Match(html);
        if (match.Success)
        {
            formFields["__RequestVerificationToken"] = match.Groups[1].Value;
        }

        using FormUrlEncodedContent content = new(formFields);
        using HttpRequestMessage request = new(HttpMethod.Post, page);
        request.Content = content;

        if (pageResponse.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            foreach (string cookie in cookies)
            {
                request.Headers.Add("Cookie", cookie.Split(';')[0]);
            }
        }

        return await ApiClient.Http.SendAsync(request);
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        string content = await response.Content.ReadAsStringAsync();
        using JsonDocument json = JsonDocument.Parse(content);
        return json.RootElement.TryGetProperty("errorCode", out JsonElement errorCode)
            ? errorCode.GetString()
            : null;
    }

    private async Task<int> CountOutboxRowsAsync(string type)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        return await db.OutboxMessages
            .AsNoTracking()
            .CountAsync(row => row.Type == type);
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();

    /// <summary>
    /// The budgets are singletons of the group's server and are never reset, so every test builds its own inbox.
    /// </summary>
    private sealed record GmailInbox(string Name)
    {
        public string Plain => $"{Name}@gmail.com";

        public string Dotted => $"{Name[..4]}.{Name[4..]}@gmail.com";

        public string OnGoogleMail => $"{Name}@googlemail.com";

        public string Tagged(string tag) => $"{Name}+{tag}@gmail.com";

        public static GmailInbox New() => new($"inbox{Guid.CreateVersion7():N}");
    }
}
