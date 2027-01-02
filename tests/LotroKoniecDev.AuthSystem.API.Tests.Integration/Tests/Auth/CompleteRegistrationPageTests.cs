using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// The page behind the "finish registration" mail, the only way to a new account (ADR-0093).
/// </summary>
public sealed partial class CompleteRegistrationPageTests : EndpointsTestBase
{
    private const string PagePath = "/Account/CompleteRegistration";
    private const string FormMark = "data-testid=\"complete-registration-form\"";
    private const string DeadLinkMark = "data-testid=\"complete-registration-invalid-link\"";
    private const string AccountExistsMark = "data-testid=\"complete-registration-account-exists\"";
    private const string UsernameTakenMessage = "Ta nazwa użytkownika jest już zajęta. Wybierz inną.";

    [Fact]
    public async Task CompleteRegistrationPage_ShouldCreateAConfirmedTranslatorWhoCanSignIn_WhenTheMailedLinkIsFinished()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        DateTimeOffset beforeTheForm = DateTimeOffset.UtcNow;
        using HttpResponseMessage registration = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/register", UriKind.Relative), new RegisterRequest(account.Email, true, true));
        DateTimeOffset afterTheForm = DateTimeOffset.UtcNow;
        string token = await AccountConfirmationEmailSpy.WaitForRegistrationLinkAsync(account.Email);

        // Act
        using HttpClient browser = CreateBrowser();
        using HttpResponseMessage response = await FinishAsync(browser, token, account);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldBe(new Uri($"{PagePath}?handler=Done", UriKind.Relative));

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(account.Email)).ShouldNotBeNull();
        user.UserName.ShouldBe(account.Username);
        user.EmailConfirmed.ShouldBeTrue();
        (await userManager.GetRolesAsync(user)).ShouldBe([AuthConstants.Roles.Translator]);

        // The time of the ticks on the form, not of the click on the link.
        user.PrivacyPolicyAccepted.ShouldBeTrue();
        user.PrivacyPolicyAcceptedDate.ShouldNotBeNull().ShouldBeInRange(
            beforeTheForm.AddMilliseconds(-1), afterTheForm.AddMilliseconds(1));
        user.TermsOfServiceAccepted.ShouldBeTrue();
        user.TermsOfServiceAcceptedDate.ShouldBe(user.PrivacyPolicyAcceptedDate);

        // The account runs on the contract, so nobody asked for a data-processing consent (#1073).
        user.DataProcessingConsentGiven.ShouldBeFalse();
        user.DataProcessingConsentDate.ShouldBeNull();

        (await GetAccessTokenAsync(account.Email, account.Password)).ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task CompleteRegistrationPage_ShouldShowTheFormWithTheAddressAndCreateNothing_WhenTheLinkIsOpened()
    {
        // Arrange: a mail scanner opens every link it sees
        string email = UserFactory.GenerateUniqueEmail(Faker);

        // Act
        string html = await OpenAsync(NewToken(email));

        // Assert
        html.ShouldContain(FormMark);
        html.ShouldContain($"value=\"{email}\" autocomplete=\"username\" readonly");

        // The handler refuses a password over 128 characters, so the rule list must say so too (#1046).
        html.ShouldContain("8–128 znaków");
        (await AccountExistsAsync(user => user.Email == email)).ShouldBeFalse();
    }

    [Fact]
    public async Task CompleteRegistrationPage_ShouldShowNoError_WhenTheLinkIsOpened()
    {
        // Act
        string html = await OpenAsync(NewToken(UserFactory.GenerateUniqueEmail(Faker)));

        // Assert
        html.ShouldContain(FormMark);
        html.ShouldNotContain("data-testid=\"complete-registration-error\"");
    }

    [Fact]
    public async Task CompleteRegistrationPage_ShouldNameTheShortestPasswordInItsField_WhenTheLinkIsOpened()
    {
        // Act
        string html = await OpenAsync(NewToken(UserFactory.GenerateUniqueEmail(Faker)));

        // Assert
        html.ShouldContain("placeholder=\"Minimum 8 znaków\"");
    }

    [Theory]
    [InlineData(LinkFault.Missing)]
    [InlineData(LinkFault.Changed)]
    [InlineData(LinkFault.Expired)]
    [InlineData(LinkFault.MadeForAnotherPurpose)]
    public async Task CompleteRegistrationPage_ShouldOfferANewLinkAndNameNoAddress_WhenTheLinkIsDead(LinkFault fault)
    {
        // Arrange
        string email = UserFactory.GenerateUniqueEmail(Faker);
        string goodToken = NewToken(email);
        string deadToken = fault switch
        {
            LinkFault.Missing => string.Empty,
            LinkFault.Changed => goodToken[..^4] + "AAAA",
            LinkFault.Expired => TokenMadeAt(DateTimeOffset.UtcNow - TimeSpan.FromHours(24), email),
            LinkFault.MadeForAnotherPurpose => Factory.Services.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("another purpose")
                .Protect("{}"),
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        // Act
        string html = await OpenAsync(deadToken);

        // Assert
        html.ShouldContain(DeadLinkMark);
        html.ShouldContain("href=\"/Account/Register\"");
        html.ShouldNotContain(FormMark);
        html.ShouldNotContain(email);
    }

    [Fact]
    public async Task CompleteRegistrationPage_ShouldStillShowTheForm_WhenTheLinkIsAlmostADayOld()
    {
        // Arrange
        string token = TokenMadeAt(
            DateTimeOffset.UtcNow - TimeSpan.FromHours(23.9), UserFactory.GenerateUniqueEmail(Faker));

        // Act
        string html = await OpenAsync(token);

        // Assert
        html.ShouldContain(FormMark);
    }

    /// <summary>
    /// The link died while the form was open.
    /// </summary>
    [Fact]
    public async Task CompleteRegistrationPage_ShouldCallTheLinkDeadAndCreateNothing_WhenADeadTokenIsPosted()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        using HttpClient browser = CreateBrowser();
        string antiForgeryToken = await LoadFormAsync(browser, NewToken(account.Email));
        string expiredToken = TokenMadeAt(DateTimeOffset.UtcNow - TimeSpan.FromHours(25), account.Email);

        // Act
        using HttpResponseMessage response = await PostAsync(browser, antiForgeryToken, expiredToken, account);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain(DeadLinkMark);
        (await AccountExistsAsync(user => user.Email == account.Email)).ShouldBeFalse();
    }

    /// <summary>
    /// A double click, a reload or the Back button sends one link twice (#1877). The second answer must never
    /// say that the name of the account the first one made is taken.
    /// </summary>
    [Fact]
    public async Task CompleteRegistrationPage_ShouldSayTheAccountExists_WhenOneFormIsSentTwice()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        string token = NewToken(account.Email);
        using HttpClient browser = CreateBrowser();
        string antiForgeryToken = await LoadFormAsync(browser, token);
        using HttpResponseMessage first = await PostAsync(browser, antiForgeryToken, token, account);

        // Act
        using HttpResponseMessage second = await PostAsync(browser, antiForgeryToken, token, account);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await second.Content.ReadAsStringAsync();
        html.ShouldContain(AccountExistsMark);
        html.ShouldNotContain(UsernameTakenMessage);
        (await OpenAsync(token)).ShouldContain(AccountExistsMark);
    }

    [Fact]
    public async Task CompleteRegistrationPage_ShouldMakeOneAccountAndNeverSayTheNameIsTaken_WhenOneFormIsSentAtOnce()
    {
        // Arrange
        const int sends = 6;
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        string token = NewToken(account.Email);
        using HttpClient browser = CreateBrowser();
        string antiForgeryToken = await LoadFormAsync(browser, token);

        // Act
        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, sends)
            .Select(_ => PostAsync(browser, antiForgeryToken, token, account)));

        // Assert
        responses.Count(response => response.StatusCode == HttpStatusCode.Redirect).ShouldBe(1);
        foreach (HttpResponseMessage refused in responses.Where(r => r.StatusCode != HttpStatusCode.Redirect))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await refused.Content.ReadAsStringAsync()).ShouldContain(AccountExistsMark);
        }

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        (await db.Users.AsNoTracking().CountAsync(user => user.UserName == account.Username)).ShouldBe(1);
    }

    /// <summary>
    /// The panel itself sends the reader on, not only the link in the top bar.
    /// </summary>
    [Fact]
    public async Task CompleteRegistrationPage_ShouldOfferTheSignInPageAndANewPassword_WhenTheAccountExists()
    {
        // Arrange
        (TestAccount account, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);

        // Act
        string html = await OpenAsync(NewToken(account.Email));

        // Assert
        html.ShouldContain(AccountExistsMark);
        html.ShouldContain("<a href=\"/Account/Login\" class=\"btn btn-primary btn-block\">");
        html.ShouldContain("<a href=\"/Account/ForgotPassword\" class=\"btn btn-ghost btn-block\">");
    }

    /// <summary>
    /// The reservation of #684 holds here too: an account on the address would break its holder's undo link.
    /// </summary>
    [Fact]
    public async Task CompleteRegistrationPage_ShouldRefuseAndCreateNothing_WhenTheAddressIsReserved()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        string token = NewToken(account.Email);
        using HttpClient browser = CreateBrowser();
        string antiForgeryToken = await LoadFormAsync(browser, token);
        (TestAccount holder, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        await AccountStateFactory.ReserveAddressAsync(Factory.Services, holder.Email, account.Email);

        // Act
        string opened = await OpenAsync(token);
        using HttpResponseMessage posted = await PostAsync(browser, antiForgeryToken, token, account);

        // Assert
        opened.ShouldContain(AccountExistsMark);
        (await posted.Content.ReadAsStringAsync()).ShouldContain(AccountExistsMark);
        (await AccountExistsAsync(user => user.Email == account.Email)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteRegistrationPage_ShouldSayTheNameIsTakenAndKeepTheLink_WhenAnotherAccountHasTheUsername(
        bool inOtherLetterCase)
    {
        // Arrange: names are unique whatever the letter case is (ADR-0022)
        (TestAccount other, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        string token = NewToken(account.Email);
        using HttpClient browser = CreateBrowser();
        string takenName = inOtherLetterCase ? other.Username.ToUpperInvariant() : other.Username;

        // Act
        using HttpResponseMessage refused = await FinishAsync(browser, token, account with { Username = takenName });
        using HttpResponseMessage retried = await FinishAsync(browser, token, account);

        // Assert
        string html = await refused.Content.ReadAsStringAsync();
        html.ShouldContain(UsernameTakenMessage);
        html.ShouldContain(FormMark);
        retried.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task CompleteRegistrationPage_ShouldSayThePasswordLeakedAndKeepTheLink_WhenItAppearsInDataBreaches()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker, "Leaked1!pass");
        Factory.PwnedPasswords.MarkBreached(account.Password);
        string token = NewToken(account.Email);
        using HttpClient browser = CreateBrowser();

        // Act
        using HttpResponseMessage refused = await FinishAsync(browser, token, account);
        using HttpResponseMessage retried = await FinishAsync(browser, token, account with { Password = "TestPass1!" });

        // Assert
        (await refused.Content.ReadAsStringAsync())
            .ShouldContain("To hasło pojawiło się w wyciekach danych, wybierz inne.");
        retried.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    /// <summary>
    /// ADR-0066: a breach service that is down lets the password through instead of taking registration down.
    /// The password here is one the service would refuse.
    /// </summary>
    [Fact]
    public async Task CompleteRegistrationPage_ShouldCreateTheAccount_WhenThePwnedPasswordsServiceIsDown()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        Factory.PwnedPasswords.MarkBreached(account.Password);
        Factory.PwnedPasswords.TakeDown();
        using HttpClient browser = CreateBrowser();

        // Act
        using HttpResponseMessage response = await FinishAsync(browser, NewToken(account.Email), account);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Theory]
    [InlineData("kasia 92", "TestPass1!", null, "Nazwa użytkownika może zawierać tylko litery i cyfry, bez spacji.")]
    [InlineData("kasia.92", "TestPass1!", null, "Nazwa użytkownika może zawierać tylko litery i cyfry, bez spacji.")]
    [InlineData("kasia_92", "TestPass1!", null, "Nazwa użytkownika może zawierać tylko litery i cyfry, bez spacji.")]
    [InlineData("kasia@92", "TestPass1!", null, "Nazwa użytkownika może zawierać tylko litery i cyfry, bez spacji.")]
    [InlineData("kaśka92", "TestPass1!", null, "Nazwa użytkownika może zawierać tylko litery i cyfry, bez spacji.")]
    [InlineData("", "TestPass1!", null, "Wszystkie pola są wymagane.")]
    [InlineData("kasia92", "", null, "Wszystkie pola są wymagane.")]
    [InlineData("kasia92", "TestPass1!", "TestPass2!", "Hasła nie są identyczne.")]
    [InlineData("kasia92", "weak", null, "Upewnij się, że hasło spełnia wymagania, i spróbuj ponownie.")]
    public async Task CompleteRegistrationPage_ShouldNameTheProblemAndCreateNothing_WhenAFieldBreaksARule(
        string username,
        string password,
        string? repeatedPassword,
        string expectedMessage)
    {
        // Arrange
        TestAccount account = new(username, UserFactory.GenerateUniqueEmail(Faker), password);
        string token = NewToken(account.Email);
        using HttpClient browser = CreateBrowser();
        string antiForgeryToken = await LoadFormAsync(browser, token);

        // Act
        using HttpResponseMessage response =
            await PostAsync(browser, antiForgeryToken, token, account, repeatedPassword);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain(expectedMessage);
        html.ShouldContain(FormMark);
        (await AccountExistsAsync(user => user.Email == account.Email)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(150, true)]
    [InlineData(151, false)]
    public async Task CompleteRegistrationPage_ShouldNameTheLengthLimit_OnlyWhenTheUsernameIsOverIt(
        int length,
        bool accepted)
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker) with { Username = Faker.Random.AlphaNumeric(length) };
        using HttpClient browser = CreateBrowser();

        // Act
        using HttpResponseMessage response = await FinishAsync(browser, NewToken(account.Email), account);

        // Assert
        response.StatusCode.ShouldBe(accepted ? HttpStatusCode.Redirect : HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync())
            .Contains("Nazwa użytkownika może mieć co najwyżej 150 znaków.", StringComparison.Ordinal)
            .ShouldBe(!accepted);
    }

    [Fact]
    public async Task CompleteRegistrationPage_ShouldTrimTheUsername_WhenItIsTypedWithSpacesAround()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        using HttpClient browser = CreateBrowser();

        // Act
        using HttpResponseMessage response = await FinishAsync(
            browser, NewToken(account.Email), account with { Username = $" {account.Username} " });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await AccountExistsAsync(user => user.UserName == account.Username)).ShouldBeTrue();
    }

    /// <summary>
    /// The address comes from the link. A form that carries another one must not move the account there.
    /// </summary>
    [Fact]
    public async Task CompleteRegistrationPage_ShouldKeepTheAddressOfTheLink_WhenTheFormCarriesAnotherOne()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        string otherEmail = UserFactory.GenerateUniqueEmail(Faker);
        string token = NewToken(account.Email);
        using HttpClient browser = CreateBrowser();
        Dictionary<string, string> form = BuildForm(await LoadFormAsync(browser, token), token, account, null);
        form["Email"] = otherEmail;

        // Act
        using FormUrlEncodedContent content = new(form);
        using HttpResponseMessage response = await browser.PostAsync(new Uri(PagePath, UriKind.Relative), content);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await AccountExistsAsync(user => user.Email == account.Email)).ShouldBeTrue();
        (await AccountExistsAsync(user => user.Email == otherEmail)).ShouldBeFalse();
    }

    [Fact]
    public async Task CompleteRegistrationPage_ShouldSendTheReaderToTheSignInPage_WhenTheDoneViewIsOpened()
    {
        // Act
        string html = await ApiClient.Http.GetStringAsync(new Uri($"{PagePath}?handler=Done", UriKind.Relative));

        // Assert
        html.ShouldContain("data-testid=\"complete-registration-success\"");
        html.ShouldContain("href=\"/Account/Login\"");
        html.ShouldNotContain("<form");
    }

    /// <summary>
    /// The panel itself sends the reader on, not only the link in the top bar.
    /// </summary>
    [Fact]
    public async Task CompleteRegistrationPage_ShouldOfferTheSignInButtonInThePanel_WhenTheDoneViewIsOpened()
    {
        // Act
        string html = await ApiClient.Http.GetStringAsync(new Uri($"{PagePath}?handler=Done", UriKind.Relative));

        // Assert
        html.ShouldContain("<a href=\"/Account/Login\" class=\"btn btn-primary btn-block\">");
    }

    /// <summary>
    /// The daily report counts this line as "New accounts", and the runbook reads it next to 2774.
    /// </summary>
    [Fact]
    public async Task CompleteRegistrationPage_ShouldLogTheNewAccountByItsId_WhenTheLinkIsFinished()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        using CapturingLoggerFactory log = new();
        await using WebApplicationFactory<Program> host = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                // A second relay on this database could take a row another test waits for.
                AuthSystemApiFactory.RemoveHostedService<OutboxRelay>(services);
                services.AddSingleton<ILoggerFactory>(log);
            }));
        using HttpClient browser =
            host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Act
        using HttpResponseMessage response = await FinishAsync(browser, NewToken(account.Email), account);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        ApplicationUser user = await db.Users.AsNoTracking().SingleAsync(row => row.Email == account.Email);
        CapturingLoggerFactory.LogEntry entry = log.Entries
            .Where(entry => entry.EventId.Id == EventIds.RegisterCompleted)
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldContain(user.Id.ToString());
        entry.Message.ShouldNotContain(account.Email);
    }

    public enum LinkFault
    {
        Missing,
        Changed,
        Expired,
        MadeForAnotherPurpose
    }

    public CompleteRegistrationPageTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    private string NewToken(string email) =>
        Factory.Services.GetRequiredService<RegistrationLinkTokens>().Create(email, DateTimeOffset.UtcNow);

    private string TokenMadeAt(DateTimeOffset madeAt, string email) =>
        new RegistrationLinkTokens(
                Factory.Services.GetRequiredService<IDataProtectionProvider>(),
                new FakeTimeProvider(madeAt))
            .Create(email, madeAt);

    private HttpClient CreateBrowser() =>
        Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private async Task<string> OpenAsync(string token)
    {
        using HttpClient browser = CreateBrowser();
        using HttpResponseMessage response = await browser.GetAsync(PageUri(token));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<HttpResponseMessage> FinishAsync(HttpClient browser, string token, TestAccount account) =>
        await PostAsync(browser, await LoadFormAsync(browser, token), token, account);

    private static async Task<string> LoadFormAsync(HttpClient browser, string token)
    {
        string html = await browser.GetStringAsync(PageUri(token));
        Match match = AntiForgeryTokenRegex().Match(html);
        match.Success.ShouldBeTrue("A good link must show a form.");
        return match.Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient browser,
        string antiForgeryToken,
        string token,
        TestAccount account,
        string? repeatedPassword = null)
    {
        using FormUrlEncodedContent content = new(BuildForm(antiForgeryToken, token, account, repeatedPassword));
        return await browser.PostAsync(PageUri(token), content);
    }

    private static Dictionary<string, string> BuildForm(
        string antiForgeryToken,
        string token,
        TestAccount account,
        string? repeatedPassword) => new()
        {
            ["__RequestVerificationToken"] = antiForgeryToken,
            ["Token"] = token,
            ["Username"] = account.Username,
            ["Password"] = account.Password,
            ["ConfirmPassword"] = repeatedPassword ?? account.Password
        };

    private static Uri PageUri(string token) =>
        new($"{PagePath}?token={Uri.EscapeDataString(token)}", UriKind.Relative);

    private async Task<bool> AccountExistsAsync(
        System.Linq.Expressions.Expression<Func<ApplicationUser, bool>> predicate)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.Users.AsNoTracking().AnyAsync(predicate);
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();
}
