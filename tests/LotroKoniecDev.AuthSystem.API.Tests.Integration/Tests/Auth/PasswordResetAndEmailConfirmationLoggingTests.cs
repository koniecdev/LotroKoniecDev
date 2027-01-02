using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Pages.Account;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.EmailConfirmation;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// A page and its API endpoint share one implementation (#862), and each still writes its own log lines, or
/// none. A line counts under any category of the sign-in server, so one from the shared part shows too.
/// </summary>
public sealed partial class PasswordResetAndEmailConfirmationLoggingTests : EndpointsTestBase
{
    private const string NewPassword = "NewPass99!";
    private const string WrongToken = "not-the-mailed-token";

    // ILogger<T> writes a nested type with a dot, where Type.FullName has a plus.
    private static readonly string ForgotPasswordHandler = typeof(ForgotPassword.Handler).FullName!.Replace('+', '.');
    private static readonly string ResetPasswordHandler = typeof(ResetPassword.Handler).FullName!.Replace('+', '.');
    private static readonly string ConfirmEmailHandler = typeof(ConfirmEmail.Handler).FullName!.Replace('+', '.');

    private static readonly string ForgotPasswordPage = typeof(ForgotPasswordModel).FullName!;
    private static readonly string ResetPasswordPage = typeof(ResetPasswordModel).FullName!;
    private static readonly string ConfirmEmailPage = typeof(ConfirmEmailModel).FullName!;

    /// <summary>
    /// Other classes write their own lines on some of these branches, such as the session revoker after a
    /// reset, so the tests look only at the lines of these flows.
    /// </summary>
    private static readonly int[] FlowEventIds =
    [
        EventIds.EmailConfirmationFailed,
        EventIds.ForgotPasswordNonExistent,
        EventIds.ResetPasswordFailed,
        EventIds.EmailConfirmedViaUi,
        EventIds.PasswordResetRequestQueued,
        EventIds.PasswordResetCompletedViaUi,
        EventIds.ResetPasswordDeletionScheduled,
        EventIds.PasswordResetRequestThrottled
    ];

    private readonly CapturingLoggerFactory _log = new();
    private readonly WebApplicationFactory<Program> _host;

    private IReadOnlyList<LogLine> FlowLines =>
        _log.Entries
            .Where(entry => entry.Category.StartsWith("LotroKoniecDev.AuthSystem.API", StringComparison.Ordinal)
                && FlowEventIds.Contains(entry.EventId.Id))
            .Select(entry => new LogLine(entry.Category, entry.EventId.Id, entry.Level, entry.Message))
            .ToList();

    [Fact]
    public async Task ForgotPasswordPage_ShouldLogNothing_WhenTheAddressHasNoAccount()
    {
        // Act
        PageAnswer answer = await PostForgotPasswordPageAsync(UserFactory.GenerateUniqueEmail(Faker));

        // Assert
        answer.Html.ShouldContain("Jeśli konto istnieje");
        FlowLines.ShouldBeEmpty();
    }

    [Fact]
    public async Task ForgotPasswordEndpoint_ShouldLogTheMaskedAddressAsInformation_WhenTheAddressHasNoAccount()
    {
        // Act
        ApiAnswer answer = await PostJsonAsync("auth/forgot-password", new ForgotPasswordRequest("nobody862@example.com"));

        // Assert
        answer.Status.ShouldBe(HttpStatusCode.OK);
        FlowLines.ShouldBe(
        [
            new LogLine(
                ForgotPasswordHandler,
                EventIds.ForgotPasswordNonExistent,
                LogLevel.Information,
                "Password reset requested for non-existent email n***@example.com")
        ]);
    }

    /// <summary>
    /// The address is the one the caller typed, not the stored one, so the test types it in capitals.
    /// </summary>
    [Fact]
    public async Task ForgotPasswordPage_ShouldWarnWithTheTypedAddressMasked_WhenTheSendBudgetIsSpent()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        await AccountStateFactory.SpendPasswordResetBudgetAsync(_host.Services, account.Email);
        string typedEmail = account.Email.ToUpperInvariant();

        // Act
        PageAnswer answer = await PostForgotPasswordPageAsync(typedEmail);

        // Assert
        answer.Html.ShouldContain("Jeśli konto istnieje");
        FlowLines.ShouldBe(
        [
            new LogLine(
                ForgotPasswordPage,
                EventIds.PasswordResetRequestThrottled,
                LogLevel.Warning,
                $"Password reset request throttled for {Masked(typedEmail)}: the send budget is spent")
        ]);
    }

    [Fact]
    public async Task ForgotPasswordEndpoint_ShouldWarnWithTheTypedAddressMasked_WhenTheSendBudgetIsSpent()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        await AccountStateFactory.SpendPasswordResetBudgetAsync(_host.Services, account.Email);
        string typedEmail = account.Email.ToUpperInvariant();

        // Act
        ApiAnswer answer = await PostJsonAsync("auth/forgot-password", new ForgotPasswordRequest(typedEmail));

        // Assert
        answer.Status.ShouldBe(HttpStatusCode.OK);
        FlowLines.ShouldBe(
        [
            new LogLine(
                ForgotPasswordHandler,
                EventIds.PasswordResetRequestThrottled,
                LogLevel.Warning,
                $"Password reset request throttled for {Masked(typedEmail)}: the send budget is spent")
        ]);
    }

    [Fact]
    public async Task ForgotPasswordPage_ShouldLogTheAccountAsInformation_WhenTheRequestIsQueued()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();

        // Act
        PageAnswer answer = await PostForgotPasswordPageAsync(account.Email);

        // Assert
        answer.Html.ShouldContain("Jeśli konto istnieje");
        FlowLines.ShouldBe(
        [
            new LogLine(
                ForgotPasswordPage,
                EventIds.PasswordResetRequestQueued,
                LogLevel.Information,
                $"Password reset request queued for user {account.Id}")
        ]);
    }

    [Fact]
    public async Task ForgotPasswordEndpoint_ShouldLogNothing_WhenTheRequestIsQueued()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();

        // Act
        ApiAnswer answer = await PostJsonAsync("auth/forgot-password", new ForgotPasswordRequest(account.Email));

        // Assert
        answer.Status.ShouldBe(HttpStatusCode.OK);
        FlowLines.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResetPasswordPage_ShouldLogNothing_WhenTheLinkIsDead(bool accountExists)
    {
        // Arrange
        string email = accountExists
            ? (await RegisterConfirmedAsync()).Email
            : UserFactory.GenerateUniqueEmail(Faker);

        // Act
        PageAnswer answer = await PostResetPasswordPageAsync(email, WrongToken);

        // Assert
        answer.Html.ShouldContain("Link resetu wygasł lub jest nieprawidłowy");
        FlowLines.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResetPasswordEndpoint_ShouldLogNothing_WhenTheTokenIsWrong(bool accountExists)
    {
        // Arrange
        string email = accountExists
            ? (await RegisterConfirmedAsync()).Email
            : UserFactory.GenerateUniqueEmail(Faker);

        // Act
        ApiAnswer answer = await PostJsonAsync(
            "auth/reset-password", new ResetPasswordRequest(email, WrongToken, NewPassword));

        // Assert
        answer.ErrorCode.ShouldBe("Auth.InvalidPasswordResetToken");
        FlowLines.ShouldBeEmpty();
    }

    [Fact]
    public async Task ResetPasswordPage_ShouldWarnWithTheAccount_WhenTheDeletionIsScheduled()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        await AccountStateFactory.ScheduleDeletionAsync(_host.Services, account.Email);
        string token = await CreatePasswordResetTokenAsync(account.Email);

        // Act
        PageAnswer answer = await PostResetPasswordPageAsync(account.Email, token);

        // Assert
        answer.Html.ShouldContain("Link resetu wygasł lub jest nieprawidłowy");
        FlowLines.ShouldBe(
        [
            new LogLine(
                ResetPasswordPage,
                EventIds.ResetPasswordDeletionScheduled,
                LogLevel.Warning,
                $"Password reset blocked for user {account.Id}: account deletion is scheduled")
        ]);
    }

    [Fact]
    public async Task ResetPasswordEndpoint_ShouldWarnWithTheAccount_WhenTheDeletionIsScheduled()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        await AccountStateFactory.ScheduleDeletionAsync(_host.Services, account.Email);
        string token = await CreatePasswordResetTokenAsync(account.Email);

        // Act
        ApiAnswer answer = await PostJsonAsync(
            "auth/reset-password", new ResetPasswordRequest(account.Email, token, NewPassword));

        // Assert
        answer.ErrorCode.ShouldBe("Auth.InvalidPasswordResetToken");
        FlowLines.ShouldBe(
        [
            new LogLine(
                ResetPasswordHandler,
                EventIds.ResetPasswordDeletionScheduled,
                LogLevel.Warning,
                $"Password reset blocked for user {account.Id}: account deletion is scheduled")
        ]);
    }

    [Fact]
    public async Task ResetPasswordPage_ShouldLogNothing_WhenThePasswordIsInDataBreaches()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        string token = await CreatePasswordResetTokenAsync(account.Email);
        Factory.PwnedPasswords.MarkBreached(NewPassword);

        // Act
        PageAnswer answer = await PostResetPasswordPageAsync(account.Email, token);

        // Assert
        answer.Html.ShouldContain("To hasło pojawiło się w wyciekach danych, wybierz inne.");
        FlowLines.ShouldBeEmpty();
    }

    [Fact]
    public async Task ResetPasswordEndpoint_ShouldLogNothing_WhenThePasswordIsInDataBreaches()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        string token = await CreatePasswordResetTokenAsync(account.Email);
        Factory.PwnedPasswords.MarkBreached(NewPassword);

        // Act
        ApiAnswer answer = await PostJsonAsync(
            "auth/reset-password", new ResetPasswordRequest(account.Email, token, NewPassword));

        // Assert
        answer.ErrorCode.ShouldBe("Auth.PasswordFoundInBreaches");
        FlowLines.ShouldBeEmpty();
    }

    [Fact]
    public async Task ResetPasswordPage_ShouldWarnWithTheErrorCodes_WhenIdentityRefusesTheSave()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        await AccountStateFactory.StoreANameTheRulesRefuseAsync(_host.Services, account.Email);
        string token = await CreatePasswordResetTokenAsync(account.Email);

        // Act
        PageAnswer answer = await PostResetPasswordPageAsync(account.Email, token);

        // Assert
        answer.Html.ShouldContain("Spróbuj jeszcze raz. Jeśli błąd się powtórzy, napisz do nas.");
        FlowLines.ShouldBe(
        [
            new LogLine(
                ResetPasswordPage,
                EventIds.ResetPasswordFailed,
                LogLevel.Warning,
                $"Password reset failed via UI for user {account.Id}. Error codes: InvalidUserName")
        ]);
    }

    [Fact]
    public async Task ResetPasswordEndpoint_ShouldWarnAndAnswerWithIdentitysText_WhenIdentityRefusesTheSave()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        string refusedName = await AccountStateFactory.StoreANameTheRulesRefuseAsync(_host.Services, account.Email);
        string token = await CreatePasswordResetTokenAsync(account.Email);
        string identityText = $"Username '{refusedName}' is invalid, can only contain letters or digits.";

        // Act
        ApiAnswer answer = await PostJsonAsync(
            "auth/reset-password", new ResetPasswordRequest(account.Email, token, NewPassword));

        // Assert
        answer.ShouldBe(new ApiAnswer(HttpStatusCode.BadRequest, "Auth.PasswordResetFailed", identityText));
        FlowLines.ShouldBe(
        [
            new LogLine(
                ResetPasswordHandler,
                EventIds.ResetPasswordFailed,
                LogLevel.Warning,
                $"Password reset failed for user {account.Id}. Errors: {identityText}")
        ]);
    }

    [Fact]
    public async Task ResetPasswordPage_ShouldLogTheAccountAsInformation_WhenThePasswordIsSet()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        string token = await CreatePasswordResetTokenAsync(account.Email);

        // Act
        PageAnswer answer = await PostResetPasswordPageAsync(account.Email, token);

        // Assert
        answer.Status.ShouldBe(HttpStatusCode.Redirect);
        FlowLines.ShouldBe(
        [
            new LogLine(
                ResetPasswordPage,
                EventIds.PasswordResetCompletedViaUi,
                LogLevel.Information,
                $"Password reset completed via UI for user {account.Id}. Tokens and authorizations revoked.")
        ]);
    }

    [Fact]
    public async Task ResetPasswordEndpoint_ShouldLogNothing_WhenThePasswordIsSet()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        string token = await CreatePasswordResetTokenAsync(account.Email);

        // Act
        ApiAnswer answer = await PostJsonAsync(
            "auth/reset-password", new ResetPasswordRequest(account.Email, token, NewPassword));

        // Assert
        answer.Status.ShouldBe(HttpStatusCode.OK);
        FlowLines.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(AccountState.NoAccount)]
    [InlineData(AccountState.Unconfirmed)]
    [InlineData(AccountState.Confirmed)]
    public async Task ConfirmEmailPage_ShouldLogNothing_WhenTheLinkIsDead(AccountState state)
    {
        // Arrange
        string email = await ArrangeAddressAsync(state);

        // Act
        PageAnswer answer = await GetConfirmEmailPageAsync(email, WrongToken);

        // Assert
        answer.Html.ShouldContain("Link potwierdzający jest nieprawidłowy lub wygasł.");
        FlowLines.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(AccountState.NoAccount)]
    [InlineData(AccountState.Unconfirmed)]
    [InlineData(AccountState.Confirmed)]
    public async Task ConfirmEmailEndpoint_ShouldLogNothing_WhenTheTokenIsWrong(AccountState state)
    {
        // Arrange
        string email = await ArrangeAddressAsync(state);

        // Act
        ApiAnswer answer = await PostJsonAsync("auth/confirm-email", new ConfirmEmailRequest(email, WrongToken));

        // Assert
        answer.ErrorCode.ShouldBe("Auth.InvalidEmailConfirmationToken");
        FlowLines.ShouldBeEmpty();
    }

    [Fact]
    public async Task ConfirmEmailPage_ShouldLogNothing_WhenAConfirmedAccountOpensItsGoodLinkAgain()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        string token = await CreateEmailConfirmationTokenAsync(account.Email);

        // Act
        PageAnswer answer = await GetConfirmEmailPageAsync(account.Email, token);

        // Assert
        answer.Html.ShouldContain("Twój adres e-mail został potwierdzony");
        FlowLines.ShouldBeEmpty();
    }

    /// <summary>
    /// The page shows success here, the endpoint does not (#862).
    /// </summary>
    [Fact]
    public async Task ConfirmEmailEndpoint_ShouldCallAGoodTokenInvalidAndLogNothing_WhenTheAccountIsAlreadyConfirmed()
    {
        // Arrange
        Account account = await RegisterConfirmedAsync();
        string token = await CreateEmailConfirmationTokenAsync(account.Email);

        // Act
        ApiAnswer answer = await PostJsonAsync("auth/confirm-email", new ConfirmEmailRequest(account.Email, token));

        // Assert
        answer.ErrorCode.ShouldBe("Auth.InvalidEmailConfirmationToken");
        FlowLines.ShouldBeEmpty();
    }

    [Fact]
    public async Task ConfirmEmailPage_ShouldWarnWithTheErrorCodes_WhenIdentityRefusesTheSave()
    {
        // Arrange
        Account account = await RegisterUnconfirmedAsync();
        await AccountStateFactory.StoreANameTheRulesRefuseAsync(_host.Services, account.Email);
        string token = await CreateEmailConfirmationTokenAsync(account.Email);

        // Act
        PageAnswer answer = await GetConfirmEmailPageAsync(account.Email, token);

        // Assert
        answer.Html.ShouldContain("Nie udało się potwierdzić adresu");
        FlowLines.ShouldBe(
        [
            new LogLine(
                ConfirmEmailPage,
                EventIds.EmailConfirmationFailed,
                LogLevel.Warning,
                $"Email confirmation failed via UI for user {account.Id}. Error codes: InvalidUserName")
        ]);
    }

    [Fact]
    public async Task ConfirmEmailEndpoint_ShouldWarnAndAnswerWithIdentitysText_WhenIdentityRefusesTheSave()
    {
        // Arrange
        Account account = await RegisterUnconfirmedAsync();
        string refusedName = await AccountStateFactory.StoreANameTheRulesRefuseAsync(_host.Services, account.Email);
        string token = await CreateEmailConfirmationTokenAsync(account.Email);
        string identityText = $"Username '{refusedName}' is invalid, can only contain letters or digits.";

        // Act
        ApiAnswer answer = await PostJsonAsync("auth/confirm-email", new ConfirmEmailRequest(account.Email, token));

        // Assert
        answer.ShouldBe(new ApiAnswer(HttpStatusCode.BadRequest, "Auth.EmailConfirmationFailed", identityText));
        FlowLines.ShouldBe(
        [
            new LogLine(
                ConfirmEmailHandler,
                EventIds.EmailConfirmationFailed,
                LogLevel.Warning,
                $"Email confirmation failed for user {account.Id}. Errors: {identityText}")
        ]);
    }

    [Fact]
    public async Task ConfirmEmailPage_ShouldLogTheAccountAsInformation_WhenTheAddressIsConfirmed()
    {
        // Arrange
        Account account = await RegisterUnconfirmedAsync();
        string token = await CreateEmailConfirmationTokenAsync(account.Email);

        // Act
        PageAnswer answer = await GetConfirmEmailPageAsync(account.Email, token);

        // Assert
        answer.Html.ShouldContain("Twój adres e-mail został potwierdzony");
        FlowLines.ShouldBe(
        [
            new LogLine(
                ConfirmEmailPage,
                EventIds.EmailConfirmedViaUi,
                LogLevel.Information,
                $"Email confirmed via UI for user {account.Id}.")
        ]);
    }

    [Fact]
    public async Task ConfirmEmailEndpoint_ShouldLogNothing_WhenTheAddressIsConfirmed()
    {
        // Arrange
        Account account = await RegisterUnconfirmedAsync();
        string token = await CreateEmailConfirmationTokenAsync(account.Email);

        // Act
        ApiAnswer answer = await PostJsonAsync("auth/confirm-email", new ConfirmEmailRequest(account.Email, token));

        // Assert
        answer.Status.ShouldBe(HttpStatusCode.OK);
        FlowLines.ShouldBeEmpty();
    }

    public override async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        _log.Dispose();
        await base.DisposeAsync();
    }

    public PasswordResetAndEmailConfirmationLoggingTests(AuthSystemApiFactory appFactory) : base(appFactory)
    {
        _host = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                // A second relay on this database could take a row another test waits for.
                AuthSystemApiFactory.RemoveHostedService<OutboxRelay>(services);

                services.AddSingleton<ILoggerFactory>(_log);
            }));
    }

    public enum AccountState
    {
        NoAccount,
        Unconfirmed,
        Confirmed
    }

    private async Task<string> ArrangeAddressAsync(AccountState state) =>
        state switch
        {
            AccountState.NoAccount => UserFactory.GenerateUniqueEmail(Faker),
            AccountState.Unconfirmed => (await RegisterUnconfirmedAsync()).Email,
            AccountState.Confirmed => (await RegisterConfirmedAsync()).Email,
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null)
        };

    private async Task<Account> RegisterConfirmedAsync()
    {
        (RegisterRequest request, IdentityId identityId) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy);
        return new Account(request.Email, identityId.Value);
    }

    private async Task<Account> RegisterUnconfirmedAsync()
    {
        (RegisterRequest request, IdentityId identityId) =
            await UserFactory.RegisterRandomUserUnconfirmedAsync(ApiClient, Faker, AccountConfirmationEmailSpy);
        return new Account(request.Email, identityId.Value);
    }

    private Task<string> CreatePasswordResetTokenAsync(string email) =>
        CreateTokenAsync(email, (userManager, user) => userManager.GeneratePasswordResetTokenAsync(user));

    private Task<string> CreateEmailConfirmationTokenAsync(string email) =>
        CreateTokenAsync(email, (userManager, user) => userManager.GenerateEmailConfirmationTokenAsync(user));

    private async Task<string> CreateTokenAsync(
        string email, Func<UserManager<ApplicationUser>, ApplicationUser, Task<string>> create)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(email))!;

        return await create(userManager, user);
    }

    private Task<PageAnswer> PostForgotPasswordPageAsync(string email) =>
        PostToPageAsync("/Account/ForgotPassword", new Dictionary<string, string> { ["Email"] = email });

    private Task<PageAnswer> PostResetPasswordPageAsync(string email, string token) =>
        PostToPageAsync("/Account/ResetPassword", new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Token"] = token,
            ["NewPassword"] = NewPassword,
            ["ConfirmPassword"] = NewPassword
        });

    private async Task<PageAnswer> GetConfirmEmailPageAsync(string email, string token)
    {
        using HttpClient browser = CreateBrowser();
        using HttpResponseMessage response = await browser.GetAsync(new Uri(
            $"/Account/ConfirmEmail?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}",
            UriKind.Relative));

        return new PageAnswer(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// One client for the GET and the POST, so the antiforgery cookie carries over.
    /// </summary>
    private async Task<PageAnswer> PostToPageAsync(string page, Dictionary<string, string> formFields)
    {
        using HttpClient browser = CreateBrowser();
        using HttpResponseMessage form = await browser.GetAsync(new Uri(page, UriKind.Relative));
        form.EnsureSuccessStatusCode();

        Match antiForgeryToken = AntiForgeryTokenRegex().Match(await form.Content.ReadAsStringAsync());
        if (!antiForgeryToken.Success)
        {
            throw new InvalidOperationException($"The form on '{page}' has no antiforgery token.");
        }

        formFields["__RequestVerificationToken"] = antiForgeryToken.Groups[1].Value;

        using FormUrlEncodedContent content = new(formFields);
        using HttpResponseMessage response = await browser.PostAsync(new Uri(page, UriKind.Relative), content);

        return new PageAnswer(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// It does not follow redirects, because a redirect is the reset page's answer to a success.
    /// </summary>
    private HttpClient CreateBrowser() =>
        _host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private async Task<ApiAnswer> PostJsonAsync<TRequest>(string path, TRequest request)
    {
        using HttpClient client = _host.CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), request);
        if (response.IsSuccessStatusCode)
        {
            return new ApiAnswer(response.StatusCode, ErrorCode: null, Detail: null);
        }

        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return new ApiAnswer(
            response.StatusCode,
            problem.RootElement.GetProperty("errorCode").GetString(),
            problem.RootElement.GetProperty("detail").GetString());
    }

    private static string Masked(string email) => email[0] + "***" + email[email.IndexOf('@', StringComparison.Ordinal)..];

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();

    private sealed record Account(string Email, Guid Id);

    private sealed record LogLine(string Category, int EventId, LogLevel Level, string Message);

    private sealed record PageAnswer(HttpStatusCode Status, string Html);

    private sealed record ApiAnswer(HttpStatusCode Status, string? ErrorCode, string? Detail);
}
