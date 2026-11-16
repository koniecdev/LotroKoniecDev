using System.Data.Common;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Services.Gdpr;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Account;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Identity;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.SecurityEvents;

/// <summary>
/// Every event of the agreed list lands in the trail with the change it describes (spec 0015, ADR-0075).
/// In Testing <c>UseForwardedHeaders</c> trusts every peer, so <c>X-Forwarded-For</c> plays the address
/// Caddy resolves.
/// </summary>
public sealed partial class SecurityEventTrailTests : EndpointsTestBase
{
    private const string Password = "TestPass1!";
    private const string NewPassword = "NewTestPass2@";
    private const string VisitorAddress = "203.0.113.50";
    private const string VisitorBrowser = "Mozilla/5.0 (trail test)";
    private const string ForwardedForHeader = "X-Forwarded-For";
    private const string WebsiteContainerAddress = "10.60.0.7";

    // Built rather than written out, so no secret scanner mistakes test data for a key.
    private static readonly string FrontendKey = new('k', 40);

    public SecurityEventTrailTests(AuthSystemApiFactory appFactory) : base(appFactory)
    {
    }

    [Fact]
    public async Task Registration_ShouldRecordTheAccountAndTheConfirmedAddress()
    {
        // Act
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);

        // Assert
        List<SecurityEvent> events = await ReadEventsAsync(id.Value);
        events.Select(e => e.Kind).ShouldBe([SecurityEventKind.AccountCreated, SecurityEventKind.EmailConfirmed]);
        events[0].Actor.ShouldBe(SecurityEventActor.Visitor);
        events[0].MaskedEmail.ShouldBe(Masked(user.Email));
        events[1].Actor.ShouldBe(SecurityEventActor.MailLinkHolder);
        events.ShouldAllBe(e => e.MaskedEmail != user.Email);
    }

    [Fact]
    public async Task LoginPage_CorrectPassword_ShouldRecordTheSignInWithTheVisitorsAddressAndBrowser()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);

        // Act
        using HttpResponseMessage response = await PostToLoginPageAsync(Factory, user.Email, Password);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        SecurityEvent signIn = (await ReadEventsAsync(id.Value, SecurityEventKind.SignInSucceeded)).ShouldHaveSingleItem();
        signIn.Actor.ShouldBe(SecurityEventActor.PasswordHolder);
        signIn.IpAddress.ShouldNotBeNull().ToString().ShouldBe(VisitorAddress);
        signIn.UserAgent.ShouldBe(VisitorBrowser);
    }

    [Fact]
    public async Task LoginPage_WhenTheSignInEventLandedButItsAnswerWasLost_ShouldSignInWithOneRow()
    {
        // Arrange: EF sends the insert again, with the id the landed insert already holds (#962).
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        Factory.DbCommandFailures.FailNextAfterItRuns(
            IsSecurityEventInsert, () => new NpgsqlException("The operation has timed out", new TimeoutException()));

        // Act
        using HttpResponseMessage response = await PostToLoginPageAsync(Factory, user.Email, Password);

        // Assert
        Factory.DbCommandFailures.FailuresInjected.ShouldBe(1);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await ReadEventsAsync(id.Value, SecurityEventKind.SignInSucceeded)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task LoginPage_FiveWrongPasswords_ShouldRecordEachRefusalAndTheLockoutInTheSaveThatLocks()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);

        // Act
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using HttpResponseMessage refused = await PostToLoginPageAsync(Factory, user.Email, "Wrong-Password1!");
        }

        // Assert
        List<SecurityEvent> refusals = await ReadEventsAsync(id.Value, SecurityEventKind.SignInRefused);
        refusals.Count.ShouldBe(5);
        refusals.ShouldAllBe(e => e.Reason == SecurityEventReason.WrongPassword && e.Actor == SecurityEventActor.Visitor);
        (await ReadEventsAsync(id.Value, SecurityEventKind.LockoutStarted)).ShouldHaveSingleItem();
        (await LoadUserAsync(id.Value)).LockoutEnd.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task LoginPage_WrongPasswordFromABrowserStringCutInsideAnEmoji_ShouldStillCountAndRecord()
    {
        // Arrange: the 512-character cut falls between the halves of a surrogate pair.
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string browser = new string('a', 511) + "\U0001F600" + "tail";

        // Act
        using HttpResponseMessage response = await PostToLoginPageAsync(
            Factory, user.Email, "Wrong-Password1!", request =>
            {
                request.Headers.UserAgent.Clear();
                request.Headers.TryAddWithoutValidation("User-Agent", browser);
            });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadEventsAsync(id.Value, SecurityEventKind.SignInRefused)).ShouldHaveSingleItem()
            .UserAgent.ShouldBe(new string('a', 511));
        (await LoadUserAsync(id.Value)).AccessFailedCount.ShouldBe(1);
    }

    [Fact]
    public async Task LoginPage_WrongPasswordWhileDeletionWaits_ShouldRecordTheRefusalWithItsReason()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        await AccountStateFactory.ScheduleDeletionAsync(Factory.Services, user.Email);

        // Act
        using HttpResponseMessage response = await PostToLoginPageAsync(Factory, user.Email, "Wrong-Password1!");

        // Assert
        SecurityEvent refusal = (await ReadEventsAsync(id.Value, SecurityEventKind.SignInRefused)).ShouldHaveSingleItem();
        refusal.Reason.ShouldBe(SecurityEventReason.DeletionScheduled);
    }

    [Fact]
    public async Task PasswordGrant_WrongPasswordFiveTimes_ShouldCountAndRecordLikeTheLoginPage()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);

        // Act
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using HttpResponseMessage refused = await RequestPasswordGrantAsync(user.Email, "Wrong-Password1!");
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        // Assert
        (await ReadEventsAsync(id.Value, SecurityEventKind.SignInRefused)).Count.ShouldBe(5);
        (await ReadEventsAsync(id.Value, SecurityEventKind.LockoutStarted)).ShouldHaveSingleItem();
        (await LoadUserAsync(id.Value)).LockoutEnd.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task PasswordGrant_CorrectPassword_ShouldRecordNothing()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        int before = (await ReadEventsAsync(id.Value)).Count;

        // Act
        await GetAccessTokenAsync(user.Email, Password);

        // Assert
        (await ReadEventsAsync(id.Value)).Count.ShouldBe(before);
    }

    [Fact]
    public async Task ChangePassword_ShouldRecordTheChange_AndAWrongCurrentPasswordShouldRecordNothing()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string accessToken = await GetAccessTokenAsync(user.Email, Password);

        // Act
        using HttpResponseMessage refused = await PostWithTokenAsync(
            ApiClient.Http, "auth/change-password", accessToken, new ChangePasswordRequest("Wrong-Password1!", NewPassword));
        int afterTheRefusal = (await ReadEventsAsync(id.Value, SecurityEventKind.PasswordChanged)).Count;
        using HttpResponseMessage changed = await PostWithTokenAsync(
            ApiClient.Http, "auth/change-password", accessToken, new ChangePasswordRequest(Password, NewPassword));

        // Assert
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        changed.StatusCode.ShouldBe(HttpStatusCode.OK);
        afterTheRefusal.ShouldBe(0);
        SecurityEvent change = (await ReadEventsAsync(id.Value, SecurityEventKind.PasswordChanged)).ShouldHaveSingleItem();
        change.Actor.ShouldBe(SecurityEventActor.PasswordHolder);
    }

    [Fact]
    public async Task ForgotAndResetPassword_ShouldRecordTheRequestAndTheReset()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);

        // Act
        using HttpResponseMessage requested = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/forgot-password", UriKind.Relative), new ForgotPasswordRequest(user.Email));
        string token = await CreateUserTokenAsync(
            id.Value, TokenOptions.DefaultProvider, UserManager<ApplicationUser>.ResetPasswordTokenPurpose);
        using HttpResponseMessage invalid = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/reset-password", UriKind.Relative), new ResetPasswordRequest(user.Email, "not-a-token", NewPassword));
        int afterTheInvalidToken = (await ReadEventsAsync(id.Value, SecurityEventKind.PasswordResetCompleted)).Count;
        using HttpResponseMessage reset = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/reset-password", UriKind.Relative), new ResetPasswordRequest(user.Email, token, NewPassword));

        // Assert
        requested.StatusCode.ShouldBe(HttpStatusCode.OK);
        reset.StatusCode.ShouldBe(HttpStatusCode.OK);
        afterTheInvalidToken.ShouldBe(0);
        (await ReadEventsAsync(id.Value, SecurityEventKind.PasswordResetRequested)).ShouldHaveSingleItem()
            .Actor.ShouldBe(SecurityEventActor.Visitor);
        (await ReadEventsAsync(id.Value, SecurityEventKind.PasswordResetCompleted)).ShouldHaveSingleItem()
            .Actor.ShouldBe(SecurityEventActor.MailLinkHolder);
    }

    [Fact]
    public async Task ForgotPassword_ForAnAddressWithNoAccount_ShouldRecordNothing()
    {
        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/forgot-password", UriKind.Relative),
            new ForgotPasswordRequest(UserFactory.GenerateUniqueEmail(Faker)));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CountAllEventsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task EmailChange_ShouldRecordTheRequestTheConfirmationAndTheRevertWithBothAddressesMasked()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string accessToken = await GetAccessTokenAsync(user.Email, Password);
        string newEmail = UserFactory.GenerateUniqueEmail(Faker);

        // Act
        using HttpResponseMessage requested = await PostWithTokenAsync(
            ApiClient.Http, "auth/account/change-email", accessToken, new ChangeEmailRequest(newEmail, Password));
        string confirmToken = await CreateUserTokenAsync(
            id.Value, EmailChangeTokenProvider.ProviderName, EmailChangeTokenProvider.PurposeFor(newEmail));
        Result confirmed = await SendAsync<ConfirmEmailChange.Command, Result>(
            new ConfirmEmailChange.Command(id.Value.ToString(), newEmail, confirmToken, null, null));
        string revertToken = await CreateUserTokenAsync(
            id.Value, EmailChangeRevertTokenProvider.ProviderName, EmailChangeRevertTokenProvider.PurposeFor(user.Email, newEmail));
        Result<RevertEmailChange.RevertedEmailChange> reverted =
            await SendAsync<RevertEmailChange.Command, Result<RevertEmailChange.RevertedEmailChange>>(
                new RevertEmailChange.Command(id.Value.ToString(), user.Email, newEmail, revertToken, null, null));

        // Assert
        requested.StatusCode.ShouldBe(HttpStatusCode.OK);
        confirmed.IsSuccess.ShouldBeTrue();
        reverted.IsSuccess.ShouldBeTrue();
        SecurityEvent request = (await ReadEventsAsync(id.Value, SecurityEventKind.EmailChangeRequested)).ShouldHaveSingleItem();
        request.MaskedEmail.ShouldBe(Masked(user.Email));
        request.MaskedNewEmail.ShouldBe(Masked(newEmail));
        SecurityEvent confirmation = (await ReadEventsAsync(id.Value, SecurityEventKind.EmailChangeConfirmed)).ShouldHaveSingleItem();
        confirmation.MaskedNewEmail.ShouldBe(Masked(newEmail));
        SecurityEvent revert = (await ReadEventsAsync(id.Value, SecurityEventKind.EmailChangeReverted)).ShouldHaveSingleItem();
        revert.MaskedEmail.ShouldBe(Masked(newEmail));
        revert.MaskedNewEmail.ShouldBe(Masked(user.Email));
    }

    [Fact]
    public async Task DeletionScheduledAndCancelled_ShouldRecordBoth()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string accessToken = await GetAccessTokenAsync(user.Email, Password);

        // Act
        using HttpResponseMessage scheduled = await PostWithTokenAsync(
            ApiClient.Http, "auth/account/delete", accessToken, new DeleteAccountRequest(Password));
        string cancelToken = await CreateUserTokenAsync(
            id.Value,
            AccountDeletionCancellationTokenProvider.ProviderName,
            AccountDeletionCancellationTokenProvider.CancelDeletionPurpose);
        using HttpResponseMessage cancelled = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/account/cancel-deletion", UriKind.Relative),
            new CancelAccountDeletionRequest(user.Email, cancelToken));

        // Assert
        scheduled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        cancelled.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadEventsAsync(id.Value, SecurityEventKind.DeletionScheduled)).ShouldHaveSingleItem()
            .Actor.ShouldBe(SecurityEventActor.PasswordHolder);
        (await ReadEventsAsync(id.Value, SecurityEventKind.DeletionCancelled)).ShouldHaveSingleItem()
            .Actor.ShouldBe(SecurityEventActor.MailLinkHolder);
    }

    [Fact]
    public async Task DeleteAccount_WhenTheEventCannotBeSaved_ShouldNotScheduleTheDeletion()
    {
        // Arrange: the event and the change share one save, so a failed event insert undoes the change.
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string accessToken = await GetAccessTokenAsync(user.Email, Password);
        Factory.DbCommandFailures.FailNext(IsSecurityEventInsert, CreatePermanentFailure);

        // Act
        using HttpResponseMessage response = await PostWithTokenAsync(
            ApiClient.Http, "auth/account/delete", accessToken, new DeleteAccountRequest(Password));

        // Assert
        response.IsSuccessStatusCode.ShouldBeFalse();
        Factory.DbCommandFailures.FailuresInjected.ShouldBe(1);
        (await LoadUserAsync(id.Value)).DeletionScheduledAt.ShouldBeNull();
        (await ReadEventsAsync(id.Value, SecurityEventKind.DeletionScheduled)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Registration_WhenTheEventCannotBeSaved_ShouldCreateNoAccount()
    {
        // Arrange
        RegisterRequest request = UserFactory.GenerateRandomRegisterRequest(Faker, Password);
        Factory.DbCommandFailures.FailNext(IsSecurityEventInsert, CreatePermanentFailure);

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/register", UriKind.Relative), request);

        // Assert
        response.IsSuccessStatusCode.ShouldBeFalse();
        Factory.DbCommandFailures.FailuresInjected.ShouldBe(1);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        (await db.Users.AnyAsync(row => row.UserName == request.Username)).ShouldBeFalse();
    }

    [Fact]
    public async Task DataExport_ShouldRecordTheDownloadAndEachRefusalAfterThePermit()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string accessToken = await GetAccessTokenAsync(user.Email, Password);

        // Act
        using HttpResponseMessage noPassword = await PostWithTokenAsync(
            ApiClient.Http, "auth/account/data-export", accessToken, new DownloadAccountDataRequest(""));
        using HttpResponseMessage wrongPassword = await PostWithTokenAsync(
            ApiClient.Http, "auth/account/data-export", accessToken, new DownloadAccountDataRequest("Wrong-Password1!"));
        using HttpResponseMessage downloaded = await PostWithTokenAsync(
            ApiClient.Http, "auth/account/data-export", accessToken, new DownloadAccountDataRequest(Password));

        // Assert
        downloaded.StatusCode.ShouldBe(HttpStatusCode.OK);
        List<SecurityEvent> refusals = await ReadEventsAsync(id.Value, SecurityEventKind.DataExportRefused);
        refusals.Select(e => e.Reason).ShouldBe([SecurityEventReason.NoPassword, SecurityEventReason.WrongPassword]);
        refusals.ShouldAllBe(e => e.Actor == SecurityEventActor.SignedInUser);
        (await ReadEventsAsync(id.Value, SecurityEventKind.DataExportDownloaded)).ShouldHaveSingleItem()
            .Actor.ShouldBe(SecurityEventActor.PasswordHolder);
    }

    [Fact]
    public async Task DataExport_WhenTheConfirmationBudgetIsSpent_ShouldRecordNoRefusal()
    {
        // Arrange: a throttled refusal has not loaded the account, and the endpoint has no per-IP limit.
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string accessToken = await GetAccessTokenAsync(user.Email, Password);
        int permits = 0;
        HttpStatusCode status;
        do
        {
            using HttpResponseMessage attempt = await PostWithTokenAsync(
                ApiClient.Http, "auth/account/data-export", accessToken, new DownloadAccountDataRequest("Wrong-Password1!"));
            status = attempt.StatusCode;
            permits++;
        }
        while (status != HttpStatusCode.TooManyRequests && permits < 50);

        // Assert
        status.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ReadEventsAsync(id.Value, SecurityEventKind.DataExportRefused)).Count.ShouldBe(permits - 1);
    }

    [Fact]
    public async Task Finalizer_ShouldRecordTheErasureAsTheSystemAndKeepTheEarlierEvents()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string accessToken = await GetAccessTokenAsync(user.Email, Password);
        using HttpResponseMessage scheduled = await PostWithTokenAsync(
            ApiClient.Http, "auth/account/delete", accessToken, new DeleteAccountRequest(Password));
        await BackdateScheduleAsync(id.Value, TimeSpan.FromDays(40));
        int before = (await ReadEventsAsync(id.Value)).Count;

        // Act
        await using (AsyncServiceScope scope = Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IAccountDeletionFinalizer>()
                .FinalizeDueAccountsAsync(CancellationToken.None);
        }

        // Assert
        List<SecurityEvent> events = await ReadEventsAsync(id.Value);
        events.Count.ShouldBe(before + 1);
        SecurityEvent erasure = events.Single(e => e.Kind == SecurityEventKind.DeletionFinalized);
        erasure.Actor.ShouldBe(SecurityEventActor.System);
        erasure.IpAddress.ShouldBeNull();
        erasure.UserAgent.ShouldBeNull();
        erasure.MaskedEmail.ShouldBe(Masked(user.Email));
    }

    /// <summary>
    /// Each of the four endpoints the website calls for its visitor carries the marker; one that lost it
    /// would record the website container's address.
    /// </summary>
    [Theory]
    [InlineData("auth/account/data-export", SecurityEventKind.DataExportDownloaded)]
    [InlineData("auth/change-password", SecurityEventKind.PasswordChanged)]
    [InlineData("auth/account/delete", SecurityEventKind.DeletionScheduled)]
    [InlineData("auth/account/change-email", SecurityEventKind.EmailChangeRequested)]
    public async Task WebsiteCall_WithTheKey_ShouldRecordTheForwardedVisitorAndBrowser(string path, SecurityEventKind kind)
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        using WebApplicationFactory<Program> keyedHost = CreateKeyedHost();
        using HttpClient website = keyedHost.CreateClient();
        string accessToken = await GetAccessTokenOnAsync(website, user.Email);

        // Act
        using HttpRequestMessage request = CreateWebsiteRequest(path, accessToken, BodyFor(path), FrontendKey);
        using HttpResponseMessage response = await website.SendAsync(request);

        // Assert
        response.IsSuccessStatusCode.ShouldBeTrue();
        SecurityEvent recorded = (await ReadEventsAsync(id.Value, kind)).ShouldHaveSingleItem();
        recorded.IpAddress.ShouldNotBeNull().ToString().ShouldBe(VisitorAddress);
        recorded.UserAgent.ShouldBe(VisitorBrowser);
    }

    [Fact]
    public async Task WebsiteCall_WithAWrongKey_ShouldRecordTheConnectionNotTheForwardedValues()
    {
        // Arrange
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        using WebApplicationFactory<Program> keyedHost = CreateKeyedHost();
        using HttpClient website = keyedHost.CreateClient();
        string accessToken = await GetAccessTokenOnAsync(website, user.Email);

        // Act
        using HttpRequestMessage request = CreateWebsiteRequest(
            "auth/account/data-export", accessToken, new DownloadAccountDataRequest(Password), new string('x', 40));
        using HttpResponseMessage response = await website.SendAsync(request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        SecurityEvent download = (await ReadEventsAsync(id.Value, SecurityEventKind.DataExportDownloaded)).ShouldHaveSingleItem();
        download.IpAddress.ShouldNotBeNull().ToString().ShouldBe(WebsiteContainerAddress);
        download.UserAgent.ShouldBeNull();
    }

    [Fact]
    public async Task LoginPage_WithTheKey_ShouldIgnoreTheForwardedVisitor()
    {
        // Arrange: the website never posts to the login page, so a leaked key must not name its address.
        (RegisterRequest user, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        using WebApplicationFactory<Program> keyedHost = CreateKeyedHost();

        // Act
        using HttpResponseMessage response = await PostToLoginPageAsync(
            keyedHost, user.Email, Password, request =>
            {
                request.Headers.Add(FrontendCallerHeaders.Key, FrontendKey);
                request.Headers.Add(FrontendCallerHeaders.ClientAddress, "198.51.100.99");
                request.Headers.Add(FrontendCallerHeaders.ClientUserAgent, "forged");
            });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        SecurityEvent signIn = (await ReadEventsAsync(id.Value, SecurityEventKind.SignInSucceeded)).ShouldHaveSingleItem();
        signIn.IpAddress.ShouldNotBeNull().ToString().ShouldBe(VisitorAddress);
        signIn.UserAgent.ShouldBe(VisitorBrowser);
    }

    private WebApplicationFactory<Program> CreateKeyedHost() =>
        Factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configBuilder) =>
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "FrontendCaller:Key", FrontendKey }
                })));

    /// <summary>
    /// Tokens are sealed with each host's own keys, so the keyed host issues its own.
    /// </summary>
    private static async Task<string> GetAccessTokenOnAsync(HttpClient client, string email)
    {
        using HttpResponseMessage tokenResponse =
            await RequestPasswordGrantAsync(client, email, Password, "email profile roles api");
        tokenResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument json = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    private object BodyFor(string path) =>
        path switch
        {
            "auth/account/data-export" => new DownloadAccountDataRequest(Password),
            "auth/change-password" => new ChangePasswordRequest(Password, NewPassword),
            "auth/account/delete" => new DeleteAccountRequest(Password),
            "auth/account/change-email" => new ChangeEmailRequest(UserFactory.GenerateUniqueEmail(Faker), Password),
            _ => throw new ArgumentOutOfRangeException(nameof(path), path, null)
        };

    private static HttpRequestMessage CreateWebsiteRequest(string path, string accessToken, object body, string key)
    {
        HttpRequestMessage request = new(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add(ForwardedForHeader, WebsiteContainerAddress);
        request.Headers.Add(FrontendCallerHeaders.Key, key);
        request.Headers.Add(FrontendCallerHeaders.ClientAddress, VisitorAddress);
        request.Headers.Add(FrontendCallerHeaders.ClientUserAgent, VisitorBrowser);
        return request;
    }

    private static async Task<HttpResponseMessage> PostWithTokenAsync(
        HttpClient client, string path, string accessToken, object body)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostToLoginPageAsync(
        WebApplicationFactory<Program> host,
        string email,
        string password,
        Action<HttpRequestMessage>? addHeaders = null)
    {
        using HttpClient browser = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using HttpResponseMessage page = await browser.GetAsync(new Uri("/Account/Login", UriKind.Relative));

        Dictionary<string, string> formFields = new() { ["Email"] = email, ["Password"] = password };
        Match antiForgeryToken = AntiForgeryTokenRegex().Match(await page.Content.ReadAsStringAsync());
        if (antiForgeryToken.Success)
        {
            formFields["__RequestVerificationToken"] = antiForgeryToken.Groups[1].Value;
        }

        using FormUrlEncodedContent content = new(formFields);
        using HttpRequestMessage request = new(HttpMethod.Post, "/Account/Login") { Content = content };
        request.Headers.Add(ForwardedForHeader, VisitorAddress);
        request.Headers.UserAgent.ParseAdd(VisitorBrowser);
        addHeaders?.Invoke(request);
        return await browser.SendAsync(request);
    }

    private async Task<TResult> SendAsync<TCommand, TResult>(TCommand command) where TCommand : ICommand<TResult>
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        ICommandHandler<TCommand, TResult> handler =
            scope.ServiceProvider.GetRequiredService<ICommandHandler<TCommand, TResult>>();
        return await handler.Handle(command, CancellationToken.None);
    }

    private async Task<string> CreateUserTokenAsync(Guid userId, string provider, string purpose)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        return await userManager.GenerateUserTokenAsync(user, provider, purpose);
    }

    private async Task<List<SecurityEvent>> ReadEventsAsync(Guid userId, SecurityEventKind? kind = null)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.SecurityEvents
            .AsNoTracking()
            .Where(e => e.SubjectUserId == userId && (kind == null || e.Kind == kind))
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .ToListAsync();
    }

    private async Task<int> CountAllEventsAsync()
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().SecurityEvents.CountAsync();
    }

    private async Task<ApplicationUser> LoadUserAsync(Guid userId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.Users.AsNoTracking().SingleAsync(row => row.Id == userId);
    }

    private async Task BackdateScheduleAsync(Guid userId, TimeSpan age)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        ApplicationUser user = await db.Users.SingleAsync(row => row.Id == userId);
        user.DeletionScheduledAt = DateTimeOffset.UtcNow - age;
        await db.SaveChangesAsync();
    }

    private static string Masked(string email) => string.Concat(email[0].ToString(), "***", email[email.IndexOf('@')..]);

    private static bool IsSecurityEventInsert(DbCommand command) =>
        command.CommandText.Contains("INSERT INTO", StringComparison.Ordinal)
        && command.CommandText.Contains("\"SecurityEvents\"", StringComparison.Ordinal);

    private static PostgresException CreatePermanentFailure() =>
        new("simulated permanent failure", "ERROR", "ERROR", PostgresErrorCodes.DataCorrupted);

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();
}
