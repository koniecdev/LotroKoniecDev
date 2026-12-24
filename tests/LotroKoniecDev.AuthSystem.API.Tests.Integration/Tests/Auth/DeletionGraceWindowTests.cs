using System.Globalization;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Gdpr;
using LotroKoniecDev.AuthSystem.API.Settings;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Account;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Outbox;
using OpenIddict.Abstractions;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// Cross-endpoint behaviour of the deletion grace window (ADR-0031): the login page shows the scheduled
/// state only to the password holder, the password flows and the refresh cannot bypass the window, and the
/// mailed cancel link drives the recovery.
/// </summary>
[Collection("AuthApi")]
public sealed partial class DeletionGraceWindowTests : AsyncLifetimeTestBase
{
    private const string TestPassword = "TestPass1!";
    private const string WrongPassword = "WrongPassword1!";
    private const string ApiScope = "email profile roles api";

    private readonly HttpClient _noRedirectClient;

    protected override TestApiClient ApiClient { get; }

    [Fact]
    public async Task LoginPage_ShouldShowScheduledDeletionMessage_WhenPasswordIsCorrect()
    {
        // Arrange
        (RegisterRequest registerRequest, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, TestPassword);
        DateTimeOffset finalizesAt = await ScheduleDeletionAsync(registerRequest.Email);

        // Act
        HttpResponseMessage response = await PostLoginFormAsync(registerRequest.Email, TestPassword);

        // Assert: the same minute the frontend page prints, not just the day (#890). Npgsql cuts the
        // digits below a microsecond when it saves, which never changes the minute.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain($"zaplanowane do usunięcia dnia {PolandMinuteText(finalizesAt)} czasu polskiego.");
        html.ShouldContain(
            "który wysłaliśmy na Twój adres e-mail. Nic nie przyszło po kilku minutach? Sprawdź folder Spam, a w Gmailu także pozostałe zakładki skrzynki.",
            Case.Sensitive);
    }

    [Fact]
    public async Task LoginPage_ShouldSayTheDeletionIsUnderway_OnceTheDeletionDateHasPassed()
    {
        // Arrange: #916: after its date the account waits up to a day for the daily run (ADR-0031, #780),
        // and its cancel link is already dead
        (RegisterRequest registerRequest, _) = await RegisterAndScheduleDeletionAsync();
        TimeSpan gracePeriod = Factory.Services.GetRequiredService<IOptions<GdprSettings>>().Value.DeletionGracePeriod;
        await AccountStateFactory.BackdateDeletionScheduleAsync(
            Factory.Services, registerRequest.Email, gracePeriod + TimeSpan.FromMinutes(5));

        // Act
        HttpResponseMessage response = await PostLoginFormAsync(registerRequest.Email, TestPassword);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Usuwanie Twojego konta jest w toku i nie można go już anulować.");
        html.ShouldNotContain("zaplanowane do usunięcia");
    }

    [Fact]
    public async Task LoginPage_ShouldShowGenericError_WhenPasswordIsWrongDuringGraceWindow()
    {
        // Arrange
        (RegisterRequest registerRequest, _) = await RegisterAndScheduleDeletionAsync();

        // Act
        HttpResponseMessage response = await PostLoginFormAsync(registerRequest.Email, WrongPassword);

        // Assert: the scheduled state must not leak without the correct password
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Nieprawidłowy e-mail lub hasło");
        html.ShouldNotContain("zaplanowane do usunięcia");
    }

    [Fact]
    public async Task LoginPage_ShouldKeepTheGracePeriodLock_WhenTheLockoutLimitOfWrongPasswordsArrives()
    {
        // Arrange: when the limit is reached, Identity's AccessFailedAsync replaces LockoutEnd with its own
        // short lockout, so a counted guess would end the grace period lock early (#861)
        (RegisterRequest registerRequest, _) = await RegisterAndScheduleDeletionAsync();
        int lockoutLimit = MaxFailedAccessAttempts();

        // Act
        for (int attempt = 0; attempt < lockoutLimit; attempt++)
        {
            HttpResponseMessage response = await PostLoginFormAsync(registerRequest.Email, WrongPassword);
            string html = await response.Content.ReadAsStringAsync();
            html.ShouldContain("Nieprawidłowy e-mail lub hasło", customMessage: "the POST must reach the credential check");
        }

        // Assert
        ApplicationUser user = await GetUserAsync(registerRequest.Email);
        user.LockoutEnd.ShouldBe(GracePeriodEnd(user));
    }

    [Fact]
    public async Task ForgotPassword_ShouldPretendSuccessWithoutSendingEmail_DuringGraceWindow()
    {
        // Arrange
        (RegisterRequest registerRequest, _) = await RegisterAndScheduleDeletionAsync();

        // Act
        HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/forgot-password", UriKind.Relative),
            new ForgotPasswordRequest(registerRequest.Email));

        // Assert: success, so nobody learns which accounts exist, but no reset mail. The processor checks
        // the schedule (ADR-0038), so the test waits for the inbox row before it checks.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        OutboxMessage? outboxRow = await OutboxAssertions.WaitForOutboxRowAsync(
            Factory, row => row.Type == nameof(PasswordResetRequested));
        outboxRow.ShouldNotBeNull();
        (await OutboxAssertions.WaitForInboxRowsAsync(Factory, outboxRow.Id)).ShouldBe(1);
        PasswordResetEmailSpy.ResetEmailsTo(registerRequest.Email).ShouldBeEmpty();
    }

    [Fact]
    public async Task ResetPassword_ShouldRejectPreIssuedToken_DuringGraceWindow()
    {
        // Arrange: obtain a reset token before scheduling the deletion
        (RegisterRequest registerRequest, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, TestPassword);

        HttpResponseMessage forgotResponse = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/forgot-password", UriKind.Relative),
            new ForgotPasswordRequest(registerRequest.Email));
        forgotResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        await PasswordResetEmailSpy.WaitForCaptureAsync(registerRequest.Email);
        string preIssuedResetToken = PasswordResetEmailSpy.LastResetTokenSentTo(registerRequest.Email)!;

        await ScheduleDeletionAsync(registerRequest.Email);

        // Act: the pre-issued token must not restore access during the grace window
        HttpResponseMessage resetResponse = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/reset-password", UriKind.Relative),
            new ResetPasswordRequest(registerRequest.Email, preIssuedResetToken, "BrandNewPass1!"));

        // Assert
        resetResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await resetResponse.Content.ReadAsStringAsync();
        body.ShouldContain("Auth.InvalidPasswordResetToken");
    }

    /// <summary>
    /// The token is made after the schedule, so only the check of the schedule can refuse it (#1661).
    /// </summary>
    [Fact]
    public async Task ResetPassword_ShouldRefuseAGoodTokenAndKeepTheDeletionLock_DuringGraceWindow()
    {
        // Arrange
        (RegisterRequest registerRequest, _) = await RegisterAndScheduleDeletionAsync();
        ApplicationUser scheduled = await GetUserAsync(registerRequest.Email);
        string resetToken = await CreateResetTokenAsync(registerRequest.Email);

        // Act
        HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/reset-password", UriKind.Relative),
            new ResetPasswordRequest(registerRequest.Email, resetToken, "BrandNewPass1!"));

        // Assert
        (await response.Content.ReadAsStringAsync()).ShouldContain("Auth.InvalidPasswordResetToken");
        ApplicationUser user = await GetUserAsync(registerRequest.Email);
        user.LockoutEnd.ShouldBe(scheduled.LockoutEnd);
        user.DeletionScheduledAt.ShouldBe(scheduled.DeletionScheduledAt);
    }

    /// <inheritdoc cref="ResetPassword_ShouldRefuseAGoodTokenAndKeepTheDeletionLock_DuringGraceWindow"/>
    [Fact]
    public async Task ResetPasswordPage_Post_ShouldRefuseAGoodTokenAndKeepTheDeletionLock_DuringGraceWindow()
    {
        // Arrange
        (RegisterRequest registerRequest, _) = await RegisterAndScheduleDeletionAsync();
        ApplicationUser scheduled = await GetUserAsync(registerRequest.Email);
        string resetToken = await CreateResetTokenAsync(registerRequest.Email);

        // Act
        HttpResponseMessage response = await PostResetPasswordFormAsync(
            registerRequest.Email, resetToken, "BrandNewPass1!");

        // Assert
        (await response.Content.ReadAsStringAsync())
            .ShouldContain("Link resetu wygasł lub jest nieprawidłowy");
        ApplicationUser user = await GetUserAsync(registerRequest.Email);
        user.LockoutEnd.ShouldBe(scheduled.LockoutEnd);
        user.DeletionScheduledAt.ShouldBe(scheduled.DeletionScheduledAt);
    }

    [Fact]
    public async Task ChangePassword_ShouldBeBlockedAndPreserveCancelToken_DuringGraceWindow()
    {
        // Arrange: the ADR-0031 threat: the attacker holds a pre-schedule access token and the password,
        // and tries to rotate the stamp the mailed cancel token is bound to
        (RegisterRequest registerRequest, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, TestPassword);
        string preScheduleAccessToken = await GetAccessTokenAsync(registerRequest.Email);
        await ScheduleDeletionAsync(registerRequest.Email);
        string cancelToken = AccountDeletionEmailSpy.LastCancelTokenSentTo(registerRequest.Email)!;

        // The cancel token was made at delivery, against the stamp set at scheduling (ADR-0038 decision 2).

        ChangePasswordRequest changeRequest = new(TestPassword, "AttackerNewPass1!");
        using HttpRequestMessage request = new(HttpMethod.Post, "auth/change-password");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", preScheduleAccessToken);
        request.Content = JsonContent.Create(changeRequest);

        // Act
        HttpResponseMessage response = await ApiClient.Http.SendAsync(request);

        // Assert: blocked, and the emailed cancel link still works afterwards
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("Auth.DeletionAlreadyScheduled");

        HttpResponseMessage cancelResponse = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/account/cancel-deletion", UriKind.Relative),
            new CancelAccountDeletionRequest(registerRequest.Email, cancelToken));
        cancelResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RefreshGrant_ShouldRejectRefreshToken_DuringGraceWindow()
    {
        // Arrange: a refresh token issued before scheduling; revocation on schedule is best-effort, so
        // the refresh-grant gate is the guarantee
        (RegisterRequest registerRequest, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, TestPassword);

        HttpResponseMessage loginResponse =
            await PostPasswordGrantAsync(registerRequest.Email, TestPassword, $"{ApiScope} offline_access");
        loginResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string loginContent = await loginResponse.Content.ReadAsStringAsync();
        string refreshToken;
        using (JsonDocument loginJson = JsonDocument.Parse(loginContent))
        {
            refreshToken = loginJson.RootElement.GetProperty("refresh_token").GetString()!;
        }

        await ScheduleDeletionAsync(registerRequest.Email);

        using FormUrlEncodedContent refreshGrant = new(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = "lotrokoniecdev-test"
        });

        // Act
        HttpResponseMessage refreshResponse = await ApiClient.Http.PostAsync(
            new Uri("connect/token", UriKind.Relative), refreshGrant);

        // Assert: a scheduled account must not refresh its way back to a usable token
        refreshResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task DeleteAccount_ShouldRevokeRefreshTokensIssuedBeforeTheSchedule()
    {
        // Arrange: the refresh gate refuses this token on its own, so only the row shows the revoke ran
        (RegisterRequest registerRequest, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, TestPassword);

        using FormUrlEncodedContent passwordGrant = new(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = registerRequest.Email,
            ["password"] = TestPassword,
            ["client_id"] = "lotrokoniecdev-test",
            ["scope"] = "email profile roles api offline_access"
        });
        using HttpResponseMessage loginResponse = await ApiClient.Http.PostAsync(
            new Uri("connect/token", UriKind.Relative), passwordGrant);
        loginResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string loginContent = await loginResponse.Content.ReadAsStringAsync();
        string refreshToken;
        using (JsonDocument loginJson = JsonDocument.Parse(loginContent))
        {
            refreshToken = loginJson.RootElement.GetProperty("refresh_token").GetString()!;
        }

        // Act
        await ScheduleDeletionAsync(registerRequest.Email);

        // Assert
        (await OpenIddictTokenState.StatusOfAsync(Factory.Services, refreshToken))
            .ShouldBe(OpenIddictConstants.Statuses.Revoked);
    }

    [Fact]
    public async Task PasswordGrant_ShouldKeepTheGracePeriodLock_WhenTheLockoutLimitOfWrongPasswordsArrives()
    {
        // Arrange
        (RegisterRequest registerRequest, _) = await RegisterAndScheduleDeletionAsync();
        int lockoutLimit = MaxFailedAccessAttempts();

        // Act
        for (int attempt = 0; attempt < lockoutLimit; attempt++)
        {
            HttpResponseMessage response = await PostPasswordGrantAsync(registerRequest.Email, WrongPassword, ApiScope);
            string body = await response.Content.ReadAsStringAsync();
            body.ShouldContain("The email/password combination is invalid.", customMessage: "the grant must reach the credential check");
        }

        // Assert
        ApplicationUser user = await GetUserAsync(registerRequest.Email);
        user.LockoutEnd.ShouldBe(GracePeriodEnd(user));
    }

    [Fact]
    public async Task CancelDeletionPage_ShouldRenderConfirmationForm_OnGet()
    {
        // Arrange
        (RegisterRequest registerRequest, string cancelToken) = await RegisterAndScheduleDeletionAsync();

        // Act: a GET (e.g. a mail scanner prefetch) must not cancel anything
        HttpResponseMessage response = await _noRedirectClient.GetAsync(new Uri(
            $"/Account/CancelDeletion?email={Uri.EscapeDataString(registerRequest.Email)}&token={Uri.EscapeDataString(cancelToken)}",
            UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("cancel-deletion-form");

        HttpResponseMessage loginResponse = await PostLoginFormAsync(registerRequest.Email, TestPassword);
        string loginHtml = await loginResponse.Content.ReadAsStringAsync();
        loginHtml.ShouldContain("zaplanowane do usunięcia");
    }

    [Fact]
    public async Task CancelDeletionPage_ShouldCancelAndRedirectToPasswordReset_OnPost()
    {
        // Arrange
        (RegisterRequest registerRequest, string cancelToken) = await RegisterAndScheduleDeletionAsync();

        string pageUrl =
            $"/Account/CancelDeletion?email={Uri.EscapeDataString(registerRequest.Email)}&token={Uri.EscapeDataString(cancelToken)}";
        HttpResponseMessage pageResponse = await _noRedirectClient.GetAsync(new Uri(pageUrl, UriKind.Relative));
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string pageHtml = await pageResponse.Content.ReadAsStringAsync();
        string? antiForgeryToken = ExtractAntiForgeryToken(pageHtml);

        Dictionary<string, string> formData = new()
        {
            ["Email"] = registerRequest.Email,
            ["Token"] = cancelToken
        };
        if (antiForgeryToken is not null)
        {
            formData["__RequestVerificationToken"] = antiForgeryToken;
        }

        using FormUrlEncodedContent content = new(formData);
        using HttpRequestMessage postRequest = new(HttpMethod.Post, pageUrl);
        postRequest.Content = content;
        if (pageResponse.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            foreach (string cookie in cookies)
            {
                postRequest.Headers.Add("Cookie", cookie.Split(';')[0]);
            }
        }

        // Act
        HttpResponseMessage response = await _noRedirectClient.SendAsync(postRequest);

        // Assert: the page hands the user straight into the forced password reset
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string? location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("/Account/ResetPassword");
        location.ShouldContain("token=");
    }

    [Fact]
    public async Task CancelDeletionPage_GetTheUsedLinkAgainInTheSameBrowser_ShouldSendItOnToTheSamePasswordForm()
    {
        // #941: Back from the password form loads the used cancel link again, and its button would call
        // the link dead.
        (RegisterRequest registerRequest, string cancelToken) = await RegisterAndScheduleDeletionAsync();
        HttpResponseMessage cancelled = await PostCancelDeletionPageAsync(_noRedirectClient, registerRequest.Email, cancelToken);
        cancelled.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        HttpResponseMessage back = await _noRedirectClient.GetAsync(
            new Uri(CancelDeletionUrl(registerRequest.Email, cancelToken), UriKind.Relative));

        back.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        back.Headers.Location.ShouldBe(cancelled.Headers.Location);
    }

    [Fact]
    public async Task CancelDeletionPage_PostTheUsedLinkAgainInTheSameBrowser_ShouldSendItOnToTheSamePasswordForm()
    {
        // A form brought back from the browser cache can send the used link once more. The second answer
        // is the first one, and the cancel does not run twice.
        (RegisterRequest registerRequest, string cancelToken) = await RegisterAndScheduleDeletionAsync();
        HttpResponseMessage cancelled = await PostCancelDeletionPageAsync(_noRedirectClient, registerRequest.Email, cancelToken);
        cancelled.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        // The used link now redirects, so the antiforgery token comes from the form of another link.
        HttpResponseMessage replay = await PostCancelDeletionPageAsync(
            _noRedirectClient, registerRequest.Email, cancelToken, formPageToken: "another-token");

        replay.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        replay.Headers.Location.ShouldBe(cancelled.Headers.Location);
    }

    [Fact]
    public async Task CancelDeletionPage_GetTheUsedLinkFromAnotherBrowser_ShouldShowTheFormAndNoPasswordForm()
    {
        // The password form carries a live reset token. Only the browser that used the cancel link may be
        // sent there again.
        (RegisterRequest registerRequest, string cancelToken) = await RegisterAndScheduleDeletionAsync();
        (await PostCancelDeletionPageAsync(_noRedirectClient, registerRequest.Email, cancelToken))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);
        using HttpClient otherBrowser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        HttpResponseMessage response = await otherBrowser.GetAsync(
            new Uri(CancelDeletionUrl(registerRequest.Email, cancelToken), UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("cancel-deletion-form");
    }

    [Fact]
    public async Task CancelDeletionPage_PostThatIsRefused_ShouldLeaveNoNextStepCookie()
    {
        // Only a done cancel may leave the cookie. After a refusal the deletion is still scheduled.
        (RegisterRequest registerRequest, _) = await RegisterAndScheduleDeletionAsync();

        HttpResponseMessage response = await PostCancelDeletionPageAsync(_noRedirectClient, registerRequest.Email, "not-a-real-token");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies);
        (cookies ?? []).ShouldNotContain(cookie => cookie.StartsWith(".lotrokoniecdev.used-link.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CancelDeletionPage_PostALinkMailedAfterTheCancelWindow_ShouldShowTheInvalidOrExpiredText()
    {
        // #947: a late e-mail carries a token that is still valid on its own, but the window it belongs
        // to is over. The page answers as it does for any bad link, and the deletion stays.
        (RegisterRequest registerRequest, string cancelToken) = await RegisterAndScheduleDeletionAsync();
        TimeSpan gracePeriod = Factory.Services.GetRequiredService<IOptions<GdprSettings>>().Value.DeletionGracePeriod;
        await AccountStateFactory.BackdateDeletionScheduleAsync(
            Factory.Services, registerRequest.Email, gracePeriod + TimeSpan.FromMinutes(5));

        HttpResponseMessage response = await PostCancelDeletionPageAsync(_noRedirectClient, registerRequest.Email, cancelToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync())
            .ShouldContain("Link anulujący usunięcie konta jest nieprawidłowy lub wygasł.");
        (await GetUserAsync(registerRequest.Email)).DeletionScheduledAt.ShouldNotBeNull();
    }

    public DeletionGraceWindowTests(AuthSystemApiFactory appFactory) : base(appFactory)
    {
        JsonSerializerOptions jsonSerializerOptions =
            appFactory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;

        ApiClient = new TestApiClient(appFactory.CreateClient(), jsonSerializerOptions);

        _noRedirectClient = appFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
    }

    private static string CancelDeletionUrl(string email, string token) =>
        $"/Account/CancelDeletion?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";

    private static async Task<HttpResponseMessage> PostCancelDeletionPageAsync(
        HttpClient client, string email, string token, string? formPageToken = null)
    {
        string pageUrl = CancelDeletionUrl(email, token);
        HttpResponseMessage pageResponse = await client.GetAsync(
            new Uri(CancelDeletionUrl(email, formPageToken ?? token), UriKind.Relative));
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        Dictionary<string, string> formData = new()
        {
            ["Email"] = email,
            ["Token"] = token
        };
        string? antiForgeryToken = ExtractAntiForgeryToken(await pageResponse.Content.ReadAsStringAsync());
        if (antiForgeryToken is not null)
        {
            formData["__RequestVerificationToken"] = antiForgeryToken;
        }

        using FormUrlEncodedContent content = new(formData);
        using HttpRequestMessage postRequest = new(HttpMethod.Post, pageUrl);
        postRequest.Content = content;
        return await client.SendAsync(postRequest);
    }

    private async Task<(RegisterRequest Request, string CancelToken)> RegisterAndScheduleDeletionAsync()
    {
        (RegisterRequest registerRequest, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, TestPassword);

        await ScheduleDeletionAsync(registerRequest.Email);

        return (registerRequest, AccountDeletionEmailSpy.LastCancelTokenSentTo(registerRequest.Email)!);
    }

    /// <summary>
    /// Returns the moment from the <c>X-Deletion-Finalizes-At</c> header, which is what the frontend
    /// page prints.
    /// </summary>
    private async Task<DateTimeOffset> ScheduleDeletionAsync(string email)
    {
        string accessToken = await GetAccessTokenAsync(email);

        DeleteAccountRequest deleteRequest = new(TestPassword);
        using HttpRequestMessage request = new(HttpMethod.Post, "auth/account/delete");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = JsonContent.Create(deleteRequest);

        HttpResponseMessage response = await ApiClient.Http.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The cancel token arrives through the pipeline (ADR-0038) and not with the request. Callers
        // read it off the spy right after this returns, so wait for the delivery here.
        await AccountDeletionEmailSpy.WaitForScheduledCaptureAsync(email);

        string finalizesAtHeader = response.Headers.GetValues(DeleteAccount.DeletionFinalizesAtHeader).Single();
        return DateTimeOffset.Parse(finalizesAtHeader, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }

    private async Task<string> GetAccessTokenAsync(string email)
    {
        HttpResponseMessage tokenResponse = await PostPasswordGrantAsync(email, TestPassword, ApiScope);
        tokenResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string content = await tokenResponse.Content.ReadAsStringAsync();
        using JsonDocument json = JsonDocument.Parse(content);
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    private async Task<HttpResponseMessage> PostPasswordGrantAsync(string email, string password, string scope)
    {
        using FormUrlEncodedContent passwordGrant = new(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = email,
            ["password"] = password,
            ["client_id"] = "lotrokoniecdev-test",
            ["scope"] = scope
        });

        return await ApiClient.Http.PostAsync(new Uri("connect/token", UriKind.Relative), passwordGrant);
    }

    private async Task<string> CreateResetTokenAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(email))!;

        return await userManager.GeneratePasswordResetTokenAsync(user);
    }

    private async Task<HttpResponseMessage> PostResetPasswordFormAsync(string email, string token, string newPassword)
    {
        HttpResponseMessage pageResponse = await _noRedirectClient.GetAsync(
            new Uri("/Account/ResetPassword", UriKind.Relative));
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        Dictionary<string, string> formData = new()
        {
            ["Email"] = email,
            ["Token"] = token,
            ["NewPassword"] = newPassword,
            ["ConfirmPassword"] = newPassword
        };
        if (ExtractAntiForgeryToken(await pageResponse.Content.ReadAsStringAsync()) is { } antiForgeryToken)
        {
            formData["__RequestVerificationToken"] = antiForgeryToken;
        }

        using FormUrlEncodedContent content = new(formData);
        return await _noRedirectClient.PostAsync(new Uri("/Account/ResetPassword", UriKind.Relative), content);
    }

    private async Task<ApplicationUser> GetUserAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Email == email);
    }

    /// <summary>
    /// Written out here instead of calling the production helper, so a change to its format fails the
    /// test instead of moving the expectation with it.
    /// </summary>
    private static string PolandMinuteText(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw"))
            .ToString("yyyy-MM-dd 'o' HH:mm", CultureInfo.InvariantCulture);

    private DateTimeOffset GracePeriodEnd(ApplicationUser user)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IAccountDeletionSchedule deletionSchedule = scope.ServiceProvider.GetRequiredService<IAccountDeletionSchedule>();
        return deletionSchedule.FinalizesAt(user.DeletionScheduledAt!.Value, user.EmailChangeRevertArmedAt);
    }

    private int MaxFailedAccessAttempts()
    {
        return Factory.Services.GetRequiredService<IOptions<IdentityOptions>>().Value.Lockout.MaxFailedAccessAttempts;
    }

    private async Task<HttpResponseMessage> PostLoginFormAsync(string email, string password)
    {
        HttpResponseMessage loginPageResponse = await _noRedirectClient.GetAsync(
            new Uri("/Account/Login", UriKind.Relative));
        loginPageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string loginPageHtml = await loginPageResponse.Content.ReadAsStringAsync();
        string? antiForgeryToken = ExtractAntiForgeryToken(loginPageHtml);

        Dictionary<string, string> loginFormData = new()
        {
            ["Email"] = email,
            ["Password"] = password
        };
        if (antiForgeryToken is not null)
        {
            loginFormData["__RequestVerificationToken"] = antiForgeryToken;
        }

        using FormUrlEncodedContent content = new(loginFormData);
        using HttpRequestMessage request = new(HttpMethod.Post, "/Account/Login");
        request.Content = content;
        if (loginPageResponse.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            foreach (string cookie in cookies)
            {
                request.Headers.Add("Cookie", cookie.Split(';')[0]);
            }
        }

        return await _noRedirectClient.SendAsync(request);
    }

    private static string? ExtractAntiForgeryToken(string html)
    {
        Match match = AntiForgeryTokenRegex().Match(html);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();
}
