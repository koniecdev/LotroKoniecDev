using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Settings;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

public sealed partial class RegisterPageTests : EndpointsTestBase
{
    public RegisterPageTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    [Fact]
    public async Task RegisterPage_ShouldReturnOk_WhenAccessed()
    {
        // Act
        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri("/Account/Register", UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Załóż konto");
        html.ShouldContain("Adres e-mail");

        // Both are chosen on the page behind the mailed link (ADR-0093).
        html.ShouldNotContain("name=\"Username\"");
        html.ShouldNotContain("type=\"password\"");
    }

    [Fact]
    public async Task RegisterPage_ShouldMailTheLinkAndRedirectToTheDoneView_WhenDataIsValid()
    {
        // Arrange
        string email = UserFactory.GenerateUniqueEmail(Faker);

        // Act
        using HttpResponseMessage response = await PostToRegisterPageAsync(BuildForm(email));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldBe(new Uri("/Account/Register?handler=Done", UriKind.Relative));
        await AccountConfirmationEmailSpy.WaitForRegistrationLinkAsync(email);
    }

    /// <summary>
    /// A taken address gets the free address's answer, and its owner gets a notice instead (#860), so the
    /// page never tells anyone which addresses have accounts.
    /// </summary>
    [Fact]
    public async Task RegisterPage_ShouldRedirectToTheSameDoneViewAndNotifyTheOwner_WhenTheAddressAlreadyHasAnAccount()
    {
        // Arrange
        (TestAccount existing, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);

        // Act
        using HttpResponseMessage response = await PostToRegisterPageAsync(BuildForm(existing.Email));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldBe(new Uri("/Account/Register?handler=Done", UriKind.Relative));
        await AccountConfirmationEmailSpy.WaitForRegistrationAttemptedCaptureAsync(existing.Email);
        AccountConfirmationEmailSpy.RegistrationLinkEmailsTo(existing.Email).ShouldBeEmpty();
    }

    /// <summary>
    /// A reload of this view sends nothing (#1877), and anybody can open it, so it names no address.
    /// </summary>
    [Fact]
    public async Task RegisterPage_ShouldSayWhatComesNextAndHoldNoForm_WhenTheDoneViewIsOpened()
    {
        // Act
        using HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri("/Account/Register?handler=Done", UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("data-testid=\"register-success\"");
        html.ShouldContain("Sprawdź skrzynkę e-mail");
        html.ShouldContain("działa przez 24 godziny");
        html.ShouldContain(
            "przyjdzie wiadomość, co zrobić dalej. Nic nie przyszło po kilku minutach? Sprawdź folder Spam, a w Gmailu także pozostałe zakładki skrzynki.",
            Case.Sensitive);
        html.ShouldContain("href=\"/Account/Register\"");
        html.ShouldNotContain("<form");
    }

    /// <summary>
    /// Anybody can put a return address into this view's own address, so it is checked here again.
    /// </summary>
    [Fact]
    public async Task RegisterPage_ShouldDropAForeignReturnAddress_WhenTheDoneViewIsOpenedWithOne()
    {
        // Act
        string html = await ApiClient.Http.GetStringAsync(new Uri(
            $"/Account/Register?handler=Done&returnUrl={Uri.EscapeDataString("https://evil.example/")}",
            UriKind.Relative));

        // Assert
        html.ShouldContain("href=\"/Account/Login\"");
        html.ShouldNotContain("evil.example");
    }

    /// <summary>
    /// A person whose mail did not come types the address again, and the sign-in behind it must still resume.
    /// </summary>
    [Fact]
    public async Task RegisterPage_ShouldKeepTheContinuationOnTheSendAgainLink_WhenTheDoneViewIsOpenedWithOne()
    {
        // Arrange
        string continuation = Uri.EscapeDataString("/connect/authorize?client_id=lotrokoniecdev-test&response_type=code");

        // Act
        string html = await ApiClient.Http.GetStringAsync(
            new Uri($"/Account/Register?handler=Done&returnUrl={continuation}", UriKind.Relative));

        // Assert
        html.ShouldContain($"href=\"/Account/Register?returnUrl={continuation}\"");
    }

    /// <summary>
    /// A form opened before the deploy of #1151 and sent after it. Its weak password refuses nothing.
    /// </summary>
    [Fact]
    public async Task RegisterPage_ShouldMailTheLink_WhenTheOldFormPostsAUsernameAndAPasswordToo()
    {
        // Arrange
        string email = UserFactory.GenerateUniqueEmail(Faker);
        Dictionary<string, string> oldForm = BuildForm(email);
        oldForm["Username"] = "kasia 92";
        oldForm["Password"] = "weak";
        oldForm["ConfirmPassword"] = "other";

        // Act
        using HttpResponseMessage response = await PostToRegisterPageAsync(oldForm);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await AccountConfirmationEmailSpy.WaitForRegistrationLinkAsync(email);
    }

    [Fact]
    public async Task RegisterPage_ShouldMailTheTrimmedAddress_WhenItIsTypedWithSpacesAround()
    {
        // Arrange
        string email = UserFactory.GenerateUniqueEmail(Faker);

        // Act
        using HttpResponseMessage response = await PostToRegisterPageAsync(BuildForm($" {email} "));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await AccountConfirmationEmailSpy.WaitForRegistrationLinkAsync(email);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RegisterPage_ShouldAskForTheAddress_WhenItIsEmpty(string email)
    {
        // Act
        using HttpResponseMessage response = await PostToRegisterPageAsync(BuildForm(email));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("Podaj adres e-mail.");
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(0);
    }

    [Fact]
    public async Task RegisterPage_ShouldSayToCheckTheAddress_WhenItIsNotAnAddress()
    {
        // Act
        using HttpResponseMessage response = await PostToRegisterPageAsync(BuildForm("kasia-bez-malpy"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync())
            .ShouldContain("Sprawdź, czy adres e-mail jest poprawny, i spróbuj ponownie.");
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(0);
    }

    [Fact]
    public async Task RegisterPage_ShouldShowError_WhenPrivacyPolicyNotAccepted()
    {
        // Act
        using HttpResponseMessage response = await PostToRegisterPageAsync(
            BuildForm(UserFactory.GenerateUniqueEmail(Faker), acceptedPrivacyPolicy: false));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Musisz zaakceptować politykę prywatności");

        // The request writes the row of its mail itself, so no row means no mail will come.
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(0);
    }

    [Fact]
    public async Task RegisterPage_ShouldShowError_WhenTermsOfServiceNotAccepted()
    {
        // Act
        using HttpResponseMessage response = await PostToRegisterPageAsync(
            BuildForm(UserFactory.GenerateUniqueEmail(Faker), acceptedTermsOfService: false));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Musisz zaakceptować regulamin serwisu");

        // The request writes the row of its mail itself, so no row means no mail will come.
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(0);
    }

    [Fact]
    public async Task RegisterPage_ShouldAskForNoDataProcessingConsent_WhenAccessed()
    {
        // The account runs on the contract, and a consent the user must give to get the service is not a
        // valid consent (#1073). The privacy policy and the terms stay.

        // Act
        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri("/Account/Register", UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldNotContain("AcceptedDataProcessingConsent");
        html.ShouldNotContain("przetwarzanie moich danych");
        html.ShouldContain("register-accept-privacy");
        html.ShouldContain("register-accept-terms");
    }

    [Fact]
    public async Task RegisterPage_ShouldRenderTermsConsentWithLink_WhenAccessed()
    {
        // Act
        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri("/Account/Register", UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("register-accept-terms");
        // The terms URL comes from the web client's first post-logout redirect URI (https://localhost:5001
        // here). Without it the checkbox would point at terms nobody can open.
        html.ShouldContain("""<a href="https://localhost:5001/regulamin" target="_blank" rel="noopener">regulamin serwisu</a>, w tym licencję""");
    }

    /// <summary>
    /// With no website address there is nothing to link to, but the person still has to read what the
    /// checkbox accepts.
    /// </summary>
    [Fact]
    public async Task RegisterPage_ShouldNameTheTermsWithoutALink_WhenTheWebsiteAddressIsNotConfigured()
    {
        // Arrange: blanked only after the start, because the start writes the address to the shared database
        await using WebApplicationFactory<Program> host = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(AuthSystemApiFactory.RemoveHostedService<OutboxRelay>));
        using HttpClient client = host.CreateClient();
        host.Services.GetRequiredService<IOptions<OpenIddictSettings>>().Value.WebClient.PostLogoutRedirectUris[0] =
            string.Empty;

        // Act
        string html = await client.GetStringAsync(new Uri("/Account/Register", UriKind.Relative));

        // Assert
        html.ShouldContain("regulamin serwisu, w tym licencję na wkład tłumaczeniowy.");
    }

    /// <summary>
    /// #681: the check keeps this local path, and the attribute encoding makes it harmless, so the proof
    /// reads the rendered body.
    /// </summary>
    [Theory]
    [InlineData("""/x" onfocus="alert(1)""", "/x&quot; onfocus=&quot;alert(1)")]
    [InlineData("/x<script>alert(1)</script>", "/x&lt;script&gt;alert(1)&lt;/script&gt;")]
    public async Task RegisterPage_ShouldEncodeTheReturnUrl_WhenALocalPathCarriesHtmlCharacters(
        string returnUrl,
        string expectedAttributeValue)
    {
        // Act
        HttpResponseMessage response = await GetRegisterPageAsync(returnUrl);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain($"""<input type="hidden" name="returnUrl" value="{expectedAttributeValue}" />""");
        html.ShouldNotContain(returnUrl);
    }

    /// <summary>
    /// The form tag helper leaves the antiforgery token out only when the markup sets an action itself
    /// (#681). Without the token every registration POST would answer 400.
    /// </summary>
    [Fact]
    public async Task RegisterPage_ShouldStillEmitTheAntiforgeryToken_WhenTheFormCarriesNoAction()
    {
        // Act
        HttpResponseMessage response = await GetRegisterPageAsync("/connect/authorize?client_id=web");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await response.Content.ReadAsStringAsync();
        ExtractAntiForgeryToken(html).ShouldNotBeNullOrWhiteSpace();
    }

    /// <summary>
    /// The done view's "log in" button resumes the interrupted authorization. Only the hidden field carries
    /// that target to the POST (#681), so the form goes to the bare page path.
    /// </summary>
    [Fact]
    public async Task RegisterPage_ShouldKeepTheContinuationOnTheLoginLink_WhenOnlyTheRenderedFormCarriesIt()
    {
        // Arrange
        const string continuation = "/connect/authorize?client_id=lotrokoniecdev-test&response_type=code";

        HttpResponseMessage pageResponse = await GetRegisterPageAsync(continuation);
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        string renderedPage = await pageResponse.Content.ReadAsStringAsync();

        Match hiddenField = HiddenReturnUrlRegex().Match(renderedPage);
        hiddenField.Success.ShouldBeTrue("The register form must carry the return target in a hidden field.");

        Dictionary<string, string> formFields = BuildForm(UserFactory.GenerateUniqueEmail(Faker));
        formFields["returnUrl"] = WebUtility.HtmlDecode(hiddenField.Groups[1].Value);

        // Act
        using HttpResponseMessage redirect = await PostRegisterFormAsync(pageResponse, renderedPage, formFields);
        string html = await ApiClient.Http.GetStringAsync(redirect.Headers.Location);

        // Assert
        redirect.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        html.ShouldContain("Sprawdź skrzynkę e-mail");
        html.ShouldContain($"/Account/Login?returnUrl={Uri.EscapeDataString(continuation)}");
    }

    private static Dictionary<string, string> BuildForm(
        string email,
        bool acceptedPrivacyPolicy = true,
        bool acceptedTermsOfService = true) => new()
        {
            ["Email"] = email,
            ["AcceptedPrivacyPolicy"] = acceptedPrivacyPolicy ? "true" : "false",
            ["AcceptedTermsOfService"] = acceptedTermsOfService ? "true" : "false"
        };

    private async Task<HttpResponseMessage> PostToRegisterPageAsync(Dictionary<string, string> formFields)
    {
        HttpResponseMessage pageResponse = await ApiClient.Http.GetAsync(
            new Uri("/Account/Register", UriKind.Relative));
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        return await PostRegisterFormAsync(pageResponse, await pageResponse.Content.ReadAsStringAsync(), formFields);
    }

    private async Task<HttpResponseMessage> GetRegisterPageAsync(string returnUrl) =>
        await ApiClient.Http.GetAsync(new Uri(
            $"/Account/Register?returnUrl={Uri.EscapeDataString(returnUrl)}", UriKind.Relative));

    /// <summary>
    /// Posts to the bare page path, so the hidden field alone has to carry the target; a browser would
    /// repeat the query string. It follows no redirect.
    /// </summary>
    private async Task<HttpResponseMessage> PostRegisterFormAsync(
        HttpResponseMessage pageResponse,
        string renderedPage,
        Dictionary<string, string> formFields)
    {
        if (ExtractAntiForgeryToken(renderedPage) is { } antiForgeryToken)
        {
            formFields["__RequestVerificationToken"] = antiForgeryToken;
        }

        using FormUrlEncodedContent content = new(formFields);
        using HttpRequestMessage request = new(HttpMethod.Post, "/Account/Register");
        request.Content = content;

        if (pageResponse.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            foreach (string cookie in cookies)
            {
                request.Headers.Add("Cookie", cookie.Split(';')[0]);
            }
        }

        using HttpClient client = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        return await client.SendAsync(request);
    }

    private static string? ExtractAntiForgeryToken(string html)
    {
        Match match = AntiForgeryTokenRegex().Match(html);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();

    [GeneratedRegex("""name="returnUrl"[^>]*value="([^">]*)""")]
    private static partial Regex HiddenReturnUrlRegex();
}
