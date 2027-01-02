using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.Emails;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Account;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Outbox;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.SharedKernel.Monads;
using NSubstitute;
using OpenIddict.Abstractions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// The two page legs of the e-mail change: the confirmation the new mailbox follows, and the undo the
/// old mailbox holds for 14 days (ADR-0048).
/// </summary>
public sealed partial class EmailChangePageTests : EndpointsTestBase
{
    private const string Password = "TestPass1!";
    private const string UsedLinkCookieName = ".lotrokoniecdev.used-link.email-change";

    public EmailChangePageTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    [Fact]
    public async Task ConfirmPage_Get_ShouldChangeNothing()
    {
        // Mail scanners open every link they see, so a GET that applied the change would move addresses
        // nobody clicked on.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);

        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri(ConfirmUrl(userId, newEmail, token), UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldMoveTheAddressAndKeepItConfirmed()
    {
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ApplicationUser moved = await LoadUserByIdAsync(userId);
        moved.Email.ShouldBe(newEmail);

        // RequireConfirmedEmail is on, so an address that landed unconfirmed would lock the user out
        // of their own account.
        moved.EmailConfirmed.ShouldBeTrue();
    }

    /// <summary>
    /// A wait alone must not cost the user the link. Only a change of the account in between does (#1799).
    /// </summary>
    [Fact]
    public async Task ConfirmPage_Post_ShouldMoveTheAddress_WhenTheLinkWasSentLate()
    {
        HoldMessages(nameof(EmailChangeRequested));
        (RegisterRequest user, string newEmail) = await SubmitChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        OutboxMessage? waiting = await OutboxAssertions.WaitForOutboxRowAsync(
            Factory, message => message.Type == nameof(EmailChangeRequested) && message.Attempts > 0);
        waiting.ShouldNotBeNull();
        EmailChangeEmailSpy.VerificationsTo(newEmail).ShouldBeEmpty();

        ReleaseMessages();
        await EmailChangeEmailSpy.WaitForVerificationCaptureAsync(newEmail);
        await ConfirmAsync(userId, newEmail, EmailChangeEmailSpy.LastVerificationTokenSentTo(newEmail)!);

        (await LoadUserByIdAsync(userId)).Email.ShouldBe(newEmail);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldMoveNothing_WhenThePasswordWasChangedAfterTheLinkArrived()
    {
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        string accessToken = await GetAccessTokenAsync(user.Email, Password);
        using HttpRequestMessage changePassword = new(HttpMethod.Post, "auth/change-password");
        changePassword.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        changePassword.Content = JsonContent.Create(
            new Contracts.Features.Auth.Password.ChangePasswordRequest(Password, "OtherPass2@"));
        (await ApiClient.Http.SendAsync(changePassword)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            ConfirmForm(userId, newEmail, token));

        (await response.Content.ReadAsStringAsync()).ShouldContain("Link wygasł lub jest nieprawidłowy");
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);
    }

    /// <summary>
    /// The stamp check reads the user loaded before the warning goes out, so this change passes it and a link
    /// is sent. It is dead only because the token is made from that same user.
    /// </summary>
    [Fact]
    public async Task ConfirmPage_Post_ShouldMoveNothing_WhenThePasswordWasChangedWhileTheMailsWereSent()
    {
        (RegisterRequest user, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        Guid userId = await UserIdOfAsync(user.Email);
        string newEmail = UserFactory.GenerateUniqueEmail(Faker);
        string stampAtTheRequest = (await LoadUserByIdAsync(userId)).SecurityStamp!;
        string accessToken = await GetAccessTokenAsync(user.Email, Password);
        using HttpRequestMessage changePassword = new(HttpMethod.Post, "auth/change-password");
        changePassword.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        changePassword.Content = JsonContent.Create(
            new Contracts.Features.Auth.Password.ChangePasswordRequest(Password, "OtherPass2@"));
        string? sentToken = null;
        IEmailChangeEmailSender sender = Substitute.For<IEmailChangeEmailSender>();
        sender.SendChangeRequestedWarningAsync(default, default!, default!, default, default).ReturnsForAnyArgs(
            async _ =>
            {
                (await ApiClient.Http.SendAsync(changePassword)).StatusCode.ShouldBe(HttpStatusCode.OK);
                return Result.Success();
            });
        sender.SendVerificationAsync(
                userId, newEmail, Arg.Do<string>(token => sentToken = token), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        EmailChangeRequestProcessor processor =
            ActivatorUtilities.CreateInstance<EmailChangeRequestProcessor>(scope.ServiceProvider, sender);

        Result delivery = await processor.ProcessAsync(
            new EmailChangeRequested(userId, user.Email, newEmail, SecurityStampDigest.Of(stampAtTheRequest)),
            CancellationToken.None);

        delivery.IsSuccess.ShouldBeTrue();
        sentToken.ShouldNotBeNull();
        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, sentToken),
            ConfirmForm(userId, newEmail, sentToken));
        (await response.Content.ReadAsStringAsync()).ShouldContain("Link wygasł lub jest nieprawidłowy");
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldStyleTheDoneMessageAsASuccessNotAsAnError()
    {
        // #719: a done change showed in a red error box when the page lacked the success modifier. The rule
        // lives in the shared stylesheet since #833, so the page has to load it.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        string html = await response.Content.ReadAsStringAsync();
        using HttpResponseMessage stylesheet = await ApiClient.Http.GetAsync(new Uri("/account.css", UriKind.Relative));
        string css = await stylesheet.Content.ReadAsStringAsync();

        stylesheet.StatusCode.ShouldBe(HttpStatusCode.OK);
        html.ShouldContain("class=\"auth-alert success\"");
        html.ShouldContain("<link rel=\"stylesheet\" href=\"/account.css\" />");
        css.ShouldContain(".auth-alert.success");
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldMakeTheNewAddressTheLogin()
    {
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        await ConfirmAsync(userId, newEmail, token);

        string accessToken = await GetAccessTokenAsync(newEmail, Password);

        accessToken.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ConfirmPage_PostTheUsedLinkFromAnotherBrowser_ShouldCallItDead()
    {
        // Only the browser that used the link holds its marker (#941). Anywhere else a used link is dead.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        await ConfirmAsync(userId, newEmail, token);
        using HttpClient otherBrowser = Factory.CreateClient();

        HttpResponseMessage replay = await PostToPageAsync(
            otherBrowser,
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        // The whole dead-link copy, because the page builds it in code, not in the markup (#869).
        string html = await replay.Content.ReadAsStringAsync();
        html.ShouldContain("Link wygasł lub jest nieprawidłowy");
        html.ShouldContain(
            "Link potwierdzający zmianę adresu jest nieprawidłowy lub wygasł. Link jest ważny 24 godziny "
            + "i można go użyć tylko raz. Zaloguj się i poproś o zmianę adresu jeszcze raz.");
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(newEmail);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldRedirectToADoneViewThatCarriesNoAccountValue()
    {
        // #886: the POST redirects to a done view, so a reload does not send the used link again.
        // Anybody can open the done view, so its URL names no address or token.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        HttpResponseMessage response = await PostToPageAsync(
            browser,
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.ShouldBe("/Account/ConfirmEmailChange?handler=Done");
    }

    [Fact]
    public async Task ConfirmPage_GetTheRedirectTarget_ShouldShowTheChangeAsDone()
    {
        // The done view holds no state, so a reload gets this same answer. The browser test
        // OneTimeLinkReloadTests proves that a reload repeats this GET and not the POST.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        HttpResponseMessage confirmed = await PostToPageAsync(
            browser,
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        HttpResponseMessage doneView = await browser.GetAsync(confirmed.Headers.Location!);

        doneView.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await doneView.Content.ReadAsStringAsync();
        html.ShouldContain("data-testid=\"confirm-email-change-success\"");
        html.ShouldContain("Od teraz logujesz się nowym adresem.");
        html.ShouldNotContain("Link wygasł lub jest nieprawidłowy");
        html.ShouldNotContain("data-testid=\"confirm-email-change-form\"");
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldLeaveTheUsedLinkMarkerInThisBrowser()
    {
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        HttpResponseMessage response = await PostToPageAsync(
            browser,
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            ConfirmForm(userId, newEmail, token));

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.GetValues("Set-Cookie").ShouldContain(cookie => cookie.StartsWith(UsedLinkCookieName + "=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConfirmPage_GetTheUsedLinkAgainInTheSameBrowser_ShouldShowTheChangeAsDone()
    {
        // #941: Back from the done view loads the link again, and its button would call the used link dead.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        await ConfirmAsync(userId, newEmail, token);

        HttpResponseMessage back = await ApiClient.Http.GetAsync(new Uri(ConfirmUrl(userId, newEmail, token), UriKind.Relative));

        back.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await back.Content.ReadAsStringAsync();
        html.ShouldContain("data-testid=\"confirm-email-change-success\"");
        html.ShouldNotContain("data-testid=\"confirm-email-change-form\"");
        html.ShouldNotContain("Link wygasł lub jest nieprawidłowy");
    }

    [Fact]
    public async Task ConfirmPage_PostTheUsedLinkAgainInTheSameBrowser_ShouldRedirectToTheDoneView()
    {
        // A form brought back from the browser cache can send the used link once more, so the second
        // answer is the first one.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await PostToPageAsync(browser, "/Account/ConfirmEmailChange", ConfirmUrl(userId, newEmail, token), ConfirmForm(userId, newEmail, token)))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);

        // The used link now opens the done view, which has no form, so the antiforgery token comes from the
        // form of another link.
        HttpResponseMessage replay = await PostToPageAsync(
            browser,
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, "another-token"),
            ConfirmForm(userId, newEmail, token));

        replay.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        replay.Headers.Location!.OriginalString.ShouldBe("/Account/ConfirmEmailChange?handler=Done");
    }

    [Fact]
    public async Task ConfirmPage_GetALinkThisBrowserDidNotUse_ShouldShowTheForm()
    {
        // The marker names one link. Another link opened in the same browser still gets its form.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        await ConfirmAsync(userId, newEmail, token);

        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri(ConfirmUrl(userId, newEmail, token + "x"), UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("data-testid=\"confirm-email-change-form\"");
        html.ShouldNotContain("data-testid=\"confirm-email-change-success\"");
    }

    /// <summary>
    /// A marker after a refusal would make Back say the address was changed when it was not (#941).
    /// </summary>
    [Theory]
    [InlineData(ConfirmRefusal.DeadLink)]
    [InlineData(ConfirmRefusal.AddressTaken)]
    [InlineData(ConfirmRefusal.DeletionScheduled)]
    public async Task ConfirmPage_PostThatIsRefused_ShouldLeaveNoUsedLinkMarker(ConfirmRefusal refusal)
    {
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        string sentToken = refusal is ConfirmRefusal.DeadLink ? token + "x" : token;
        if (refusal is ConfirmRefusal.AddressTaken)
        {
            await SeedUserOnAsync(newEmail);
        }

        if (refusal is ConfirmRefusal.DeletionScheduled)
        {
            await AccountStateFactory.ScheduleDeletionAsync(Factory.Services, user.Email);
        }

        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        HttpResponseMessage response = await PostToPageAsync(
            browser, "/Account/ConfirmEmailChange", ConfirmUrl(userId, newEmail, sentToken), ConfirmForm(userId, newEmail, sentToken));
        HttpResponseMessage back = await browser.GetAsync(new Uri(ConfirmUrl(userId, newEmail, sentToken), UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await back.Content.ReadAsStringAsync()).ShouldNotContain("data-testid=\"confirm-email-change-success\"");
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies);
        (cookies ?? []).ShouldNotContain(cookie => cookie.StartsWith(UsedLinkCookieName + "=", StringComparison.Ordinal));
    }

    /// <summary>
    /// The marker only matters once the link's values pass their shape check, so a broken link stays a
    /// broken link even in the browser that used its token.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmPage_AMalformedLinkWhoseTokenThisBrowserUsed_ShouldStillCallTheLinkInvalid(bool viaPost)
    {
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        await ConfirmAsync(userId, newEmail, token);
        string malformedUrl = $"/Account/ConfirmEmailChange?userId=not-a-guid&email={Uri.EscapeDataString(newEmail)}"
                              + $"&token={Uri.EscapeDataString(token)}";

        HttpResponseMessage response = viaPost
            ? await PostToPageAsync(
                "/Account/ConfirmEmailChange",
                ConfirmUrl(userId, newEmail, "another-token"),
                new Dictionary<string, string>
                {
                    ["UserId"] = "not-a-guid",
                    ["Email"] = newEmail,
                    ["Token"] = token
                })
            : await ApiClient.Http.GetAsync(new Uri(malformedUrl, UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Link wygasł lub jest nieprawidłowy");
        html.ShouldNotContain("data-testid=\"confirm-email-change-success\"");
    }

    /// <summary>
    /// Anybody can open the done view. Printed under "your address was changed", an address from the URL
    /// would show a stranger's choice as the account's new login.
    /// </summary>
    [Theory]
    [InlineData("/Account/ConfirmEmailChange?handler=Done&email=pomoc-zadzwon-500600700%40lotro-wsparcie.pl")]
    [InlineData("/Account/ConfirmEmailChange?handler=Done&email=Twoje%20konto%20zostalo%20przejete%20-%20zadzwon%20pod%20numer%20500600700")]
    [InlineData("/Account/ConfirmEmailChange?handler=Done&userId=500600700&email=500600700%40lotro-wsparcie.pl&token=500600700")]
    public async Task ConfirmPage_GetDone_ShouldPrintNoValueFromTheUrl(string url)
    {
        HttpResponseMessage response = await ApiClient.Http.GetAsync(new Uri(url, UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("data-testid=\"confirm-email-change-success\"");
        html.ShouldNotContain("500600700");
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldSayTheAddressIsTaken_WhenAnotherAccountUsesIt()
    {
        // #869: the link is good, so calling it dead would send the visitor off for a new one, and asking
        // for one would only be refused on the same address again.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        await SeedUserOnAsync(newEmail);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Ten adres należy już do innego konta");
        html.ShouldNotContain("Link wygasł lub jest nieprawidłowy");
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldSayTheDeletionIsScheduled_WhenTheAccountAwaitsDeletion()
    {
        // Scheduling through the API rotates the stamp and kills this link, so only the deletion date is
        // set here, to reach the handler's own guard (#869).
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        await AccountStateFactory.ScheduleDeletionAsync(Factory.Services, user.Email);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Usunięcie konta jest już zaplanowane");
        html.ShouldContain(
            "przez link wysłany na dotychczasowy adres konta. Nic nie przyszło po kilku minutach? Sprawdź folder Spam, a w Gmailu także pozostałe zakładki skrzynki. Po anulowaniu poproś o zmianę adresu jeszcze raz.",
            Case.Sensitive);
        html.ShouldNotContain("Link wygasł lub jest nieprawidłowy");
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);
    }

    [Fact]
    public async Task ConfirmPage_PostWithATamperedAddress_ShouldChangeNothing()
    {
        // The address is baked into the token's purpose, so editing it in the link has to fail.
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = "attacker@mordor.example",
                ["Token"] = token
            });

        (await response.Content.ReadAsStringAsync()).ShouldContain("nieprawidłowy");
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("Twoje konto zostało przejęte")]
    public async Task ConfirmPage_GetWithAMalformedUserId_RendersTheErrorStateNotACrash(string userIdInput)
    {
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();

        HttpResponseMessage response = await ApiClient.Http.GetAsync(new Uri(
            $"/Account/ConfirmEmailChange?userId={Uri.EscapeDataString(userIdInput)}"
            + $"&email={Uri.EscapeDataString(newEmail)}&token={Uri.EscapeDataString(token)}",
            UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain(
            "Link potwierdzający zmianę adresu jest nieprawidłowy. Link jest ważny 24 godziny "
            + "i można go użyć tylko raz. Zaloguj się i poproś o zmianę adresu jeszcze raz.");
        (await LoadUserByIdAsync(await UserIdOfAsync(user.Email))).Email.ShouldBe(user.Email);
    }

    [Fact]
    public async Task ConfirmPage_GetWithATextInsteadOfAnAddress_DoesNotPrintItOnThePage()
    {
        // The page is on the auth origin and carries a real button, so it must not become a place to
        // put a sentence of somebody else's choosing.
        (RegisterRequest user, _, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);
        const string injected = "Twoje konto zostalo przejete - zadzwon pod numer 500600700";

        HttpResponseMessage response = await ApiClient.Http.GetAsync(new Uri(
            $"/Account/ConfirmEmailChange?userId={userId}&email={Uri.EscapeDataString(injected)}"
            + $"&token={Uri.EscapeDataString(token)}",
            UriKind.Relative));

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldNotContain(injected);
        html.ShouldContain("nieprawidłowy");
    }

    [Fact]
    public async Task RevertPage_Get_ShouldChangeNothing()
    {
        // This link arrives in a mailbox the user reads, so a GET that reverted would undo every
        // legitimate change.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri(RevertUrl(userId, user.Email, newEmail, revertToken), UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ApplicationUser untouched = await LoadUserByIdAsync(userId);
        untouched.Email.ShouldBe(newEmail);
        untouched.PasswordHash.ShouldNotBeNull();
    }

    [Fact]
    public async Task RevertPage_Post_ShouldRestoreTheAddressAndClearThePassword()
    {
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));

        // The password is gone, so the page must send the visitor on to the reset flow. The test client
        // follows redirects, so the landing URL proves it: a bare 200 would also accept the failure
        // rendering.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.RequestMessage!.RequestUri!.ToString().ShouldContain("/Account/ResetPassword");

        ApplicationUser restored = await LoadUserByIdAsync(userId);
        restored.Email.ShouldBe(user.Email);
        restored.EmailConfirmed.ShouldBeTrue();
        restored.PasswordHash.ShouldBeNull();
    }

    [Fact]
    public async Task RevertPage_Post_ShouldLeaveTheTakeoverSessionUnableToRenewItself()
    {
        // The session is minted after the address moved, so it belongs to whoever took the account over,
        // and only the undo can end it.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;
        string takeoverRefreshToken = await GetRefreshTokenAsync(newEmail, Password);

        HttpResponseMessage revertResponse = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));
        revertResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Without this the test would also pass when the undo silently failed and the refresh was
        // refused for some unrelated reason.
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);

        using FormUrlEncodedContent refreshRequest = new(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = takeoverRefreshToken,
            ["client_id"] = "lotrokoniecdev-test"
        });

        HttpResponseMessage response = await ApiClient.Http.PostAsync(
            new Uri("connect/token", UriKind.Relative), refreshRequest);

        // The access token they hold works until it expires, which is why it lives five minutes (#686,
        // ADR-0049). The power to mint a new one must never survive the undo.
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // The stamp check refuses this refresh on its own (#848), so the row shows that the revoke ran.
        (await OpenIddictTokenState.StatusOfAsync(Factory.Services, takeoverRefreshToken)).ShouldBe(OpenIddictConstants.Statuses.Revoked);
    }

    [Fact]
    public async Task RevertPage_Post_ShouldStillWorkAfterThePasswordWasChanged()
    {
        // ADR-0048: whoever took the account over changes the password next, which rotates the stamp.
        // Every other token dies with that; this one must not.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        const string attackerPassword = "Attacker99!";
        string accessToken = await GetAccessTokenAsync(newEmail, Password);
        using HttpRequestMessage changePassword = new(HttpMethod.Post, "auth/change-password");
        changePassword.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        changePassword.Content = JsonContent.Create(
            new Contracts.Features.Auth.Password.ChangePasswordRequest(Password, attackerPassword));
        (await ApiClient.Http.SendAsync(changePassword)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));

        ApplicationUser restored = await LoadUserByIdAsync(userId);
        restored.Email.ShouldBe(user.Email);
        restored.PasswordHash.ShouldBeNull();
    }

    [Fact]
    public async Task RevertPage_Post_ShouldStillWorkAfterTheAddressWasChangedAgain()
    {
        // A takeover chain: A -> B, confirmed, then at once B -> C. A revert that insisted the account
        // still sat on B would make the owner's A -> B link match nothing, so the link must pull the
        // account back from wherever it was moved.
        (RegisterRequest user, string firstNewEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        string secondNewEmail = UserFactory.GenerateUniqueEmail(Faker);
        string accessToken = await GetAccessTokenAsync(firstNewEmail, Password);
        using HttpRequestMessage secondRequest = new(HttpMethod.Post, "auth/account/change-email");
        secondRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        secondRequest.Content = JsonContent.Create(new ChangeEmailRequest(secondNewEmail, Password));
        (await ApiClient.Http.SendAsync(secondRequest)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await EmailChangeEmailSpy.WaitForVerificationCaptureAsync(secondNewEmail);
        await ConfirmAsync(userId, secondNewEmail, EmailChangeEmailSpy.LastVerificationTokenSentTo(secondNewEmail)!);
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(secondNewEmail);

        await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, firstNewEmail, revertToken),
            RevertForm(userId, user.Email, firstNewEmail, revertToken));

        ApplicationUser restored = await LoadUserByIdAsync(userId);
        restored.Email.ShouldBe(user.Email);
        restored.PasswordHash.ShouldBeNull();
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldArmNoUndoLink_ForASecondChangeInTheSameChain()
    {
        // Only the change away from the starting address may arm an undo. A second one would mail a
        // working link to the address the attacker just took over.
        (RegisterRequest user, string firstNewEmail, Guid userId) = await CompleteChangeAsync();

        string secondNewEmail = UserFactory.GenerateUniqueEmail(Faker);
        string accessToken = await GetAccessTokenAsync(firstNewEmail, Password);
        using HttpRequestMessage secondRequest = new(HttpMethod.Post, "auth/account/change-email");
        secondRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        secondRequest.Content = JsonContent.Create(new ChangeEmailRequest(secondNewEmail, Password));
        (await ApiClient.Http.SendAsync(secondRequest)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await EmailChangeEmailSpy.WaitForVerificationCaptureAsync(secondNewEmail);
        await ConfirmAsync(userId, secondNewEmail, EmailChangeEmailSpy.LastVerificationTokenSentTo(secondNewEmail)!);
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(secondNewEmail);

        // The plain notice still goes out; the one carrying a link, which would go to the address the
        // second change left, does not.
        (await WaitForDispatchOfChangeToAsync(secondNewEmail)).ShouldBe(1);
        EmailChangeEmailSpy.ChangedNoticesTo(secondNewEmail).ShouldHaveSingleItem();
        EmailChangeEmailSpy.RevertOffersTo(firstNewEmail).ShouldBeEmpty();
        EmailChangeEmailSpy.RevertOffersTo(secondNewEmail).ShouldBeEmpty();
        EmailChangeEmailSpy.RevertOffersTo(user.Email).ShouldHaveSingleItem().TargetAddress.ShouldBe(firstNewEmail);

        // And the account still points home, so the owner's link from the first change works.
        (await LoadUserByIdAsync(userId)).EmailChangeRevertTo.ShouldBe(user.Email);
    }

    [Fact]
    public async Task RevertPage_Post_ShouldKeepTheOwnersLinkAlive_WhenTheAttackerRevertsFirst()
    {
        // The attacker only has to beat the owner to the click: they chain A -> B -> C and fire whatever
        // undo the chain gave them. Only the address the chain started from may be an undo target.
        (RegisterRequest user, string attackerFirstEmail, Guid userId) = await CompleteChangeAsync();
        string ownerRevertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        string attackerSecondEmail = UserFactory.GenerateUniqueEmail(Faker);
        string accessToken = await GetAccessTokenAsync(attackerFirstEmail, Password);
        using HttpRequestMessage secondRequest = new(HttpMethod.Post, "auth/account/change-email");
        secondRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        secondRequest.Content = JsonContent.Create(new ChangeEmailRequest(attackerSecondEmail, Password));
        (await ApiClient.Http.SendAsync(secondRequest)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await EmailChangeEmailSpy.WaitForVerificationCaptureAsync(attackerSecondEmail);
        await ConfirmAsync(userId, attackerSecondEmail, EmailChangeEmailSpy.LastVerificationTokenSentTo(attackerSecondEmail)!);
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(attackerSecondEmail);

        // Whatever undo link the second change handed the attacker, in either inbox, they fire it at
        // once, before the owner opens their mail.
        (await WaitForDispatchOfChangeToAsync(attackerSecondEmail)).ShouldBe(1);
        string? attackerRevertToken = EmailChangeEmailSpy.RevertOffersTo(attackerFirstEmail)
            .Concat(EmailChangeEmailSpy.RevertOffersTo(attackerSecondEmail))
            .LastOrDefault()?.RevertToken;
        if (attackerRevertToken is not null)
        {
            await PostToPageAsync(
                "/Account/RevertEmailChange",
                RevertUrl(userId, attackerFirstEmail, attackerSecondEmail, attackerRevertToken),
                RevertForm(userId, attackerFirstEmail, attackerSecondEmail, attackerRevertToken));
        }

        // The owner opens their link afterwards and still gets the account back.
        await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, attackerFirstEmail, ownerRevertToken),
            RevertForm(userId, user.Email, attackerFirstEmail, ownerRevertToken));

        ApplicationUser restored = await LoadUserByIdAsync(userId);
        restored.Email.ShouldBe(user.Email);
        restored.PasswordHash.ShouldBeNull();
    }

    [Fact]
    public async Task RevertPage_Post_ShouldRefuseAndKeepThePassword_WhenThePreviousAddressWasTaken()
    {
        // Nothing to go back to. Clearing the password here would lock the account out of both
        // addresses at once.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        // The reservation of #684 blocks every ordinary way onto that address, so the row is seeded through
        // the store. This branch covers a row armed before the reservation, and an arming that expired
        // before its token.
        await SeedUserOnAsync(user.Email);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));

        // Its own message, not the generic dead-link one: nothing is wrong with the link, and the
        // visitor needs to be told that their password still works and that support is the way on.
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Poprzedni adres należy już do innego konta");
        html.ShouldNotContain("Link wygasł lub jest nieprawidłowy");

        ApplicationUser untouched = await LoadUserByIdAsync(userId);
        untouched.Email.ShouldBe(newEmail);
        untouched.PasswordHash.ShouldNotBeNull();
    }

    [Fact]
    public async Task RevertPage_PostTheUsedLinkFromAnotherBrowser_ShouldCallItDead()
    {
        // A successful revert rotates the revert stamp and disarms the chain, which makes the token
        // single-use. Only the browser that used it holds the cookie for the password form (#941).
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));
        using HttpClient otherBrowser = Factory.CreateClient();

        HttpResponseMessage replay = await PostToPageAsync(
            otherBrowser,
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));

        string html = await replay.Content.ReadAsStringAsync();
        html.ShouldContain("Link wygasł lub jest nieprawidłowy");
        html.ShouldContain(
            "Linku cofającego zmianę adresu można użyć tylko raz i działa on przez 14 dni od zmiany adresu. "
            + "Jeśli nadal nie masz dostępu do konta, skontaktuj się z nami.");
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);
    }

    [Fact]
    public async Task RevertPage_GetTheUsedLinkAgainInTheSameBrowser_ShouldSendItOnToTheSamePasswordForm()
    {
        // #941: Back from the password form loads the used undo link again, and its button would call the
        // link dead.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;
        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        HttpResponseMessage reverted = await PostToPageAsync(
            browser,
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));
        reverted.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        HttpResponseMessage back = await browser.GetAsync(
            new Uri(RevertUrl(userId, user.Email, newEmail, revertToken), UriKind.Relative));

        back.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        back.Headers.Location.ShouldBe(reverted.Headers.Location);
    }

    [Fact]
    public async Task RevertPage_PostTheUsedLinkAgainInTheSameBrowser_ShouldSendItOnToTheSamePasswordForm()
    {
        // A form brought back from the browser cache can send the used link once more. The second answer
        // is the first one, and the undo does not run twice.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;
        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        HttpResponseMessage reverted = await PostToPageAsync(
            browser,
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));
        reverted.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        // The used link now redirects, so the antiforgery token comes from the form of another link.
        HttpResponseMessage replay = await PostToPageAsync(
            browser,
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, "another-token"),
            RevertForm(userId, user.Email, newEmail, revertToken));

        replay.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        replay.Headers.Location.ShouldBe(reverted.Headers.Location);
    }

    [Fact]
    public async Task RevertPage_GetTheUsedLinkAfterThePasswordWasSet_ShouldEndOnThePasswordDoneView()
    {
        // Back twice from the password done view: first the password form, then the undo link. The undo
        // link sends the browser on to the password form, and the reset's own marker shows it as done.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;
        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        HttpResponseMessage reverted = await PostToPageAsync(
            browser,
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));
        string resetLink = reverted.Headers.Location!.OriginalString;
        Dictionary<string, StringValues> resetLinkValues = QueryHelpers.ParseQuery(resetLink[resetLink.IndexOf('?', StringComparison.Ordinal)..]);
        (await PostToPageAsync(
                browser,
                "/Account/ResetPassword",
                resetLink,
                new Dictionary<string, string>
                {
                    ["Email"] = resetLinkValues["email"].ToString(),
                    ["Token"] = resetLinkValues["token"].ToString(),
                    ["NewPassword"] = "NewPass99!",
                    ["ConfirmPassword"] = "NewPass99!"
                }))
            .Headers.Location!.OriginalString.ShouldBe("/Account/ResetPassword?handler=Done");

        HttpResponseMessage back = await browser.GetAsync(
            new Uri(RevertUrl(userId, user.Email, newEmail, revertToken), UriKind.Relative));
        HttpResponseMessage landing = await browser.GetAsync(back.Headers.Location!);

        back.Headers.Location!.OriginalString.ShouldBe(resetLink);
        landing.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await landing.Content.ReadAsStringAsync();
        html.ShouldContain("data-testid=\"reset-password-success\"");
        html.ShouldNotContain("data-testid=\"reset-password-submit\"");
    }

    [Fact]
    public async Task RevertPage_GetTheUsedLinkFromAnotherBrowser_ShouldShowTheFormAndNoPasswordForm()
    {
        // The password form carries a live reset token. Only the browser that used the undo link may be sent
        // there again.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;
        await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));
        using HttpClient otherBrowser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        HttpResponseMessage response = await otherBrowser.GetAsync(
            new Uri(RevertUrl(userId, user.Email, newEmail, revertToken), UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("data-testid=\"revert-email-change-form\"");
    }

    /// <summary>
    /// Only a done undo may leave the cookie. After a refusal it would send the visitor to a password form
    /// for an account whose password still works.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevertPage_PostThatIsRefused_ShouldLeaveNoNextStepCookie(bool previousAddressTaken)
    {
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = previousAddressTaken ? EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)! : "not-a-real-token";
        if (previousAddressTaken)
        {
            await SeedUserOnAsync(user.Email);
        }

        using HttpClient browser = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        HttpResponseMessage response = await PostToPageAsync(
            browser,
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));
        HttpResponseMessage back = await browser.GetAsync(
            new Uri(RevertUrl(userId, user.Email, newEmail, revertToken), UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        back.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies);
        (cookies ?? []).ShouldNotContain(cookie => cookie.StartsWith(".lotrokoniecdev.used-link.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("../../etc/passwd")]
    public async Task RevertPage_PostWithAMalformedUserId_ShouldRenderTheErrorState(string userIdInput)
    {
        // Identity converts the id to the key type, so a non-Guid throws deep in the store. A person from
        // their inbox must see the invalid-link page, never a crash.
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        Dictionary<string, string> form = RevertForm(userId, user.Email, newEmail, revertToken);
        form["UserId"] = userIdInput;

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            form);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("nieprawidłowy");
    }

    [Fact]
    public async Task RevertPage_PostWithAForeignToken_ShouldChangeNothing()
    {
        (RegisterRequest user, string newEmail, Guid userId) = await CompleteChangeAsync();

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, "not-a-real-token"),
            RevertForm(userId, user.Email, newEmail, "not-a-real-token"));

        (await response.Content.ReadAsStringAsync()).ShouldContain("nieprawidłowy");

        ApplicationUser untouched = await LoadUserByIdAsync(userId);
        untouched.Email.ShouldBe(newEmail);
        untouched.PasswordHash.ShouldNotBeNull();
    }

    public enum ConfirmRefusal
    {
        DeadLink,
        AddressTaken,
        DeletionScheduled
    }

    /// <summary>
    /// Moves the account onto the address through the store, the only way onto an address the reservation
    /// of #684 holds: every HTTP route and <c>UserManager</c> itself refuse it (#905).
    /// </summary>
    private async Task SeedUserOnAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        IUserEmailStore<ApplicationUser> store =
            (IUserEmailStore<ApplicationUser>)scope.ServiceProvider.GetRequiredService<IUserStore<ApplicationUser>>();

        ApplicationUser squatter = new()
        {
            UserName = Faker.Random.AlphaNumeric(16),
            Email = UserFactory.GenerateUniqueEmail(Faker)
        };

        (await userManager.CreateAsync(squatter, Password)).Succeeded.ShouldBeTrue();

        // The store recomputes nothing, so the normalized address is set here, also for a re-spelling.
        await store.SetEmailAsync(squatter, email, CancellationToken.None);
        await store.SetNormalizedEmailAsync(squatter, userManager.NormalizeEmail(email), CancellationToken.None);
        (await store.UpdateAsync(squatter, CancellationToken.None)).Succeeded.ShouldBeTrue();
    }

    private async Task<(RegisterRequest User, string NewEmail, string Token)> RequestChangeAsync()
    {
        (RegisterRequest user, string newEmail) = await SubmitChangeAsync();

        await EmailChangeEmailSpy.WaitForVerificationCaptureAsync(newEmail);

        return (user, newEmail, EmailChangeEmailSpy.LastVerificationTokenSentTo(newEmail)!);
    }

    /// <summary>
    /// Only sends the form. The mails may still be on their way, or held by the test.
    /// </summary>
    private async Task<(RegisterRequest User, string NewEmail)> SubmitChangeAsync()
    {
        (RegisterRequest user, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, AccountConfirmationEmailSpy, Password);

        string accessToken = await GetAccessTokenAsync(user.Email, Password);
        string newEmail = UserFactory.GenerateUniqueEmail(Faker);

        using HttpRequestMessage request = new(HttpMethod.Post, "auth/account/change-email");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = JsonContent.Create(new ChangeEmailRequest(newEmail, Password));
        (await ApiClient.Http.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.OK);

        return (user, newEmail);
    }

    private async Task<(RegisterRequest User, string NewEmail, Guid UserId)> CompleteChangeAsync()
    {
        (RegisterRequest user, string newEmail, string token) = await RequestChangeAsync();
        Guid userId = await UserIdOfAsync(user.Email);

        await ConfirmAsync(userId, newEmail, token);

        // The confirm page answers 200 when it refuses too, so a refused confirm would only show up as a
        // mail that never came.
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(newEmail);
        await EmailChangeEmailSpy.WaitForRevertOfferAndNoticeCaptureAsync(user.Email, newEmail);

        return (user, newEmail, userId);
    }

    /// <summary>
    /// Returns the delivery's inbox row count (0 when the time runs out). A test that checks for a missing
    /// mail needs this, because waiting for another mail would rely on the send order.
    /// </summary>
    private async Task<int> WaitForDispatchOfChangeToAsync(string newEmail)
    {
        OutboxMessage? row = await OutboxAssertions.WaitForOutboxRowAsync(
            Factory,
            message => message.Type == nameof(EmailChangeCompleted)
                       && string.Equals(
                           JsonSerializer.Deserialize<EmailChangeCompleted>(message.Payload)!.NewEmail,
                           newEmail,
                           StringComparison.Ordinal));

        return row is null ? 0 : await OutboxAssertions.WaitForInboxRowsAsync(Factory, row.Id);
    }

    private async Task ConfirmAsync(Guid userId, string newEmail, string token)
    {
        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static Dictionary<string, string> ConfirmForm(Guid userId, string newEmail, string token) =>
        new()
        {
            ["UserId"] = userId.ToString(),
            ["Email"] = newEmail,
            ["Token"] = token
        };

    private static Dictionary<string, string> RevertForm(Guid userId, string from, string to, string token) =>
        new()
        {
            ["UserId"] = userId.ToString(),
            ["From"] = from,
            ["To"] = to,
            ["Token"] = token
        };

    private static string ConfirmUrl(Guid userId, string newEmail, string token) =>
        $"/Account/ConfirmEmailChange?userId={userId}&email={Uri.EscapeDataString(newEmail)}"
        + $"&token={Uri.EscapeDataString(token)}";

    private static string RevertUrl(Guid userId, string from, string to, string token) =>
        $"/Account/RevertEmailChange?userId={userId}&from={Uri.EscapeDataString(from)}"
        + $"&to={Uri.EscapeDataString(to)}&token={Uri.EscapeDataString(token)}";

    private async Task<Guid> UserIdOfAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        return await db.Set<ApplicationUser>()
            .AsNoTracking()
            .Where(user => user.NormalizedEmail == email.ToUpperInvariant())
            .Select(user => user.Id)
            .SingleAsync();
    }

    private async Task<ApplicationUser> LoadUserByIdAsync(Guid userId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        return await db.Set<ApplicationUser>().AsNoTracking().SingleAsync(user => user.Id == userId);
    }

    private Task<HttpResponseMessage> PostToPageAsync(
        string pagePath, string getUrl, Dictionary<string, string> formFields) =>
        PostToPageAsync(ApiClient.Http, pagePath, getUrl, formFields);

    private static async Task<HttpResponseMessage> PostToPageAsync(
        HttpClient client, string pagePath, string getUrl, Dictionary<string, string> formFields)
    {
        HttpResponseMessage pageResponse = await client.GetAsync(new Uri(getUrl, UriKind.Relative));
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await pageResponse.Content.ReadAsStringAsync();
        Match match = AntiForgeryTokenRegex().Match(html);
        if (match.Success)
        {
            formFields["__RequestVerificationToken"] = match.Groups[1].Value;
        }

        using FormUrlEncodedContent content = new(formFields);
        using HttpRequestMessage request = new(HttpMethod.Post, pagePath) { Content = content };

        if (pageResponse.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            foreach (string cookie in cookies)
            {
                request.Headers.Add("Cookie", cookie.Split(';')[0]);
            }
        }

        return await client.SendAsync(request);
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();
}
