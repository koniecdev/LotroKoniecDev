using System.Text.RegularExpressions;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.SharedKernel.Constants;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

public sealed partial class ResendConfirmationPageTests : EndpointsTestBase
{
    private const string SuccessMarker = "data-testid=\"resend-confirmation-success\"";

    public ResendConfirmationPageTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    [Fact]
    public async Task ResendConfirmationPage_ShouldReturnOk_WhenAccessed()
    {
        // Act
        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri("/Account/ResendConfirmation", UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Link aktywacyjny");
        html.ShouldContain("Adres e-mail");
        html.ShouldContain("Wyślij link aktywacyjny");
    }

    /// <summary>
    /// The <c>+</c> case matters: a link built without escaping would arrive with a space, and the address in
    /// the form would not be the account's (ADR-0046).
    /// </summary>
    [Fact]
    public async Task ResendConfirmationPage_ShouldPrefillTheAddress_WhenItArrivesInTheQuery()
    {
        // Arrange
        const string email = "alice+tag@example.com";

        // Act
        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri($"/Account/ResendConfirmation?email={Uri.EscapeDataString(email)}", UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        Match input = EmailInputRegex().Match(html);
        input.Success.ShouldBeTrue("Expected the resend page to render an e-mail input.");
        // Decoded, because Razor writes the '+' as the entity '&#x2B;'. What matters is the address the
        // browser puts back into the field, not how the encoder spelled it.
        WebUtility.HtmlDecode(input.Value).ShouldContain($"value=\"{email}\"");
    }

    [Fact]
    public async Task LoginPage_ShouldSendAReaderWithoutTheMailToTheForm_NotToTheResendPage()
    {
        // A person who signs up now has no account until the link is used, so the resend page could send them
        // nothing (ADR-0093). An old, not activated account gets its link after a right password.

        // Act
        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri("/Account/Login", UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("link z maila nie przyszedł? <a href=\"/Account/Register\">Zarejestruj się →</a>");
        html.ShouldNotContain("/Account/ResendConfirmation");
    }

    [Fact]
    public async Task ConfirmEmailPage_ShouldOfferLinkToResendConfirmation_WhenTokenIsInvalid()
    {
        // Act: a bare ConfirmEmail GET (no email/token) renders the expired/invalid panel
        HttpResponseMessage response = await ApiClient.Http.GetAsync(
            new Uri("/Account/ConfirmEmail", UriKind.Relative));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Link wygasł lub jest nieprawidłowy");
        html.ShouldContain("/Account/ResendConfirmation");
    }

    [Fact]
    public async Task ResendConfirmationPage_ShouldSendConfirmationEmail_WhenAccountIsUnconfirmed()
    {
        // Arrange
        (TestAccount request, _) =
            await UserFactory.RegisterRandomUserUnconfirmedAsync(ApiClient, Faker, AccountConfirmationEmailSpy);

        // Drops the activation mail, which the helper waited for, so only the resent mail is left to count.
        AccountConfirmationEmailSpy.Reset();

        // Act
        HttpResponseMessage response = await PostToResendConfirmationPageAsync(request.Email);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain(SuccessMarker);

        AccountConfirmationEmailSpy.ConfirmationEmailsTo(request.Email).ShouldHaveSingleItem()
            .ConfirmationToken.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task ResendConfirmationPage_ShouldNotSendEmail_WhenAccountIsAlreadyConfirmed()
    {
        // Arrange
        (TestAccount request, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);

        // Drops the activation mail, which the helper waited for.
        AccountConfirmationEmailSpy.Reset();

        // Act
        HttpResponseMessage response = await PostToResendConfirmationPageAsync(request.Email);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain(SuccessMarker);

        AccountConfirmationEmailSpy.ConfirmationEmailsTo(request.Email).ShouldBeEmpty();
    }

    [Fact]
    public async Task ResendConfirmationPage_ShouldNotSendEmail_WhenEmailIsUnknown()
    {
        // Arrange
        const string email = "nobody@example.com";

        // Act
        HttpResponseMessage response = await PostToResendConfirmationPageAsync(email);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain(SuccessMarker);

        AccountConfirmationEmailSpy.ConfirmationEmailsTo(email).ShouldBeEmpty();
    }

    [Fact]
    public async Task ResendConfirmationPage_ShouldSayWhereToLookForTheMail_AfterThePost()
    {
        // Act
        HttpResponseMessage response = await PostToResendConfirmationPageAsync("nobody@example.com");

        // Assert
        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain(
            "można go użyć tylko raz. Nic nie przyszło po kilku minutach? Sprawdź folder Spam, a w Gmailu także pozostałe zakładki skrzynki.",
            Case.Sensitive);
        html.ShouldNotContain("oraz folder Spam");
    }

    [Fact]
    public async Task ResendConfirmationPage_ShouldRenderIdenticalConfirmation_ForUnknownConfirmedAndUnconfirmed()
    {
        // Arrange: one account per confirmation state, plus a never-registered address
        (TestAccount unconfirmed, _) =
            await UserFactory.RegisterRandomUserUnconfirmedAsync(ApiClient, Faker, AccountConfirmationEmailSpy);
        (TestAccount confirmed, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        string unknownEmail = UserFactory.GenerateUniqueEmail(Faker);

        // Act: the neutral confirmation each input produces
        string unconfirmedHtml =
            await (await PostToResendConfirmationPageAsync(unconfirmed.Email)).Content.ReadAsStringAsync();
        string confirmedHtml =
            await (await PostToResendConfirmationPageAsync(confirmed.Email)).Content.ReadAsStringAsync();
        string unknownHtml =
            await (await PostToResendConfirmationPageAsync(unknownEmail)).Content.ReadAsStringAsync();

        // Assert: anti-enumeration: the rendered confirmation must be byte-identical
        unconfirmedHtml.ShouldContain(SuccessMarker);
        confirmedHtml.ShouldBe(unconfirmedHtml);
        unknownHtml.ShouldBe(unconfirmedHtml);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    [InlineData("missing-domain@")]
    [InlineData("with spaces@example.com")]
    public async Task ResendConfirmationPage_ShouldShowOpaqueError_AndNotSend_WhenEmailIsInvalid(string invalidEmail)
    {
        // Act
        HttpResponseMessage response = await PostToResendConfirmationPageAsync(invalidEmail);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Podaj prawidłowy adres e-mail.");
        html.ShouldNotContain(SuccessMarker);

        AccountConfirmationEmailSpy.ConfirmationEmailsTo(invalidEmail).ShouldBeEmpty();
    }

    [Fact]
    public async Task ResendConfirmationPage_ShouldShowOpaqueError_AndNotSend_WhenEmailExceedsMaxLength()
    {
        // Arrange: one over EmailConstants.MaxLength, so the shared validator rejects it before any lookup
        string overLongEmail = new string('a', EmailConstants.MaxLength) + "@example.com";

        // Act
        HttpResponseMessage response = await PostToResendConfirmationPageAsync(overLongEmail);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Podaj prawidłowy adres e-mail.");
        html.ShouldNotContain(SuccessMarker);

        AccountConfirmationEmailSpy.ConfirmationEmailsTo(overLongEmail).ShouldBeEmpty();
    }

    private async Task<HttpResponseMessage> PostToResendConfirmationPageAsync(string email)
    {
        HttpResponseMessage pageResponse = await ApiClient.Http.GetAsync(
            new Uri("/Account/ResendConfirmation", UriKind.Relative));
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await pageResponse.Content.ReadAsStringAsync();
        Dictionary<string, string> formFields = new() { ["Email"] = email };

        string? antiForgeryToken = ExtractAntiForgeryToken(html);
        if (antiForgeryToken is not null)
        {
            formFields["__RequestVerificationToken"] = antiForgeryToken;
        }

        using FormUrlEncodedContent content = new(formFields);
        using HttpRequestMessage request = new(HttpMethod.Post, "/Account/ResendConfirmation");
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

    private static string? ExtractAntiForgeryToken(string html)
    {
        Match match = AntiForgeryTokenRegex().Match(html);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();

    [GeneratedRegex("""<input[^>]*name="Email"[^>]*>""")]
    private static partial Regex EmailInputRegex();
}
