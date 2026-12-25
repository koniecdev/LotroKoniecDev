using System.Net;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Account;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;
using AuthRels = LotroKoniecDev.AuthSystem.Contracts.Hateoas.Rels;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Account;

/// <summary>
/// The box the change-address and delete-account forms show after a good post says where to look for our
/// e-mail (#1640). bUnit cannot bind SSR form data, so the forms are posted to the real Production host. The
/// auth API is a stub that accepts both.
/// </summary>
public sealed class AccountFormPostTests : IClassFixture<ProductionFrontendFactory>
{
    private const string AuthOrigin = "https://auth.staging.invalid";

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Post_TheChangeEmailForm_SaysWhereToLookForTheConfirmationMail()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost();
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost("/account/change-email", "change-email", antiforgeryToken, new Dictionary<string, string>
            {
                ["EmailInput.NewEmail"] = "sam@shire.me",
                ["EmailInput.RepeatEmail"] = "sam@shire.me",
                ["EmailInput.CurrentPassword"] = "Correct-Horse-1!"
            }));

        // Assert
        (await ReadTextAsync(posted)).ShouldContain(
            "Link jest ważny 24 godziny. Nic nie przyszło po kilku minutach? Sprawdź folder Spam, a w Gmailu także pozostałe zakładki skrzynki.",
            Case.Sensitive);
    }

    [Fact]
    public async Task Post_TheDeleteAccountForm_SaysWhereToLookForTheCancelMail()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost();
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost("/account/delete", "delete-account", antiforgeryToken, new Dictionary<string, string>
            {
                ["DeleteInput.Password"] = "Correct-Horse-1!",
                ["DeleteInput.ConfirmPhrase"] = "USUWAM"
            }));

        // Assert
        (await ReadTextAsync(posted)).ShouldContain(
            "którym możesz je anulować w ciągu 14 dni. Nic nie przyszło po kilku minutach? Sprawdź folder Spam, a w Gmailu także pozostałe zakładki skrzynki.",
            Case.Sensitive);
    }

    public AccountFormPostTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private WebApplicationFactory<Program> CreateHost() =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = new UnreachableServer());
            services.AddHttpClient("ITranslationSystemClient")
                .ConfigurePrimaryHttpMessageHandler(() => new NotFoundServer());
            services.AddHttpClient("IAuthSystemClient")
                .ConfigurePrimaryHttpMessageHandler(() => new AcceptingAuthSystem());
        }));

    private static HttpRequestMessage FormPost(
        string path,
        string formName,
        string antiforgeryToken,
        Dictionary<string, string> fields) =>
        new(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>(fields)
            {
                ["_handler"] = formName,
                ["__RequestVerificationToken"] = antiforgeryToken
            })
        };

    /// <summary>The page with every run of whitespace as one space, because the markup wraps its lines.</summary>
    private static async Task<string> ReadTextAsync(HttpResponseMessage response)
    {
        string page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        return string.Join(' ', page.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private sealed class AcceptingAuthSystem : HttpMessageHandler
    {
        private const string AccountHref = $"{AuthOrigin}/advertised/account";
        private const string ChangeEmailHref = $"{AuthOrigin}/advertised/change-email";
        private const string DeleteAccountHref = $"{AuthOrigin}/advertised/delete-account";

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");

            HttpResponseMessage response = (uri.GetLeftPart(UriPartial.Path), request.Method.Method) switch
            {
                ($"{AuthOrigin}/", "GET") => StubAnswers.HateoasJson(new AuthDiscoveryResponse("auth")
                {
                    Links = [new LinkDto(AccountHref, AuthRels.ExportAccountData, "GET")]
                }),
                (AccountHref, "GET") => StubAnswers.HateoasJson(Account()),
                (ChangeEmailHref or DeleteAccountHref, "POST") => new HttpResponseMessage(HttpStatusCode.Accepted),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };

            return Task.FromResult(response);
        }

        private static AccountDataExportResponse Account() =>
            new(
                new AuthDataExportDto(
                    Guid.Parse(SignedInSession.Subject),
                    "frodo",
                    "frodo@shire.me",
                    PhoneNumber: null,
                    EmailConfirmed: true,
                    [AuthConstants.Roles.Translator],
                    DataProcessingConsentGiven: false,
                    DataProcessingConsentDate: null,
                    PrivacyPolicyAccepted: true,
                    PrivacyPolicyAcceptedDate: DateTimeOffset.UnixEpoch,
                    TermsOfServiceAccepted: true,
                    TermsOfServiceAcceptedDate: DateTimeOffset.UnixEpoch,
                    DeletionScheduledAt: null),
                IsComplete: true)
            {
                Links =
                [
                    new LinkDto(ChangeEmailHref, AuthRels.ChangeEmail, "POST"),
                    new LinkDto(DeleteAccountHref, AuthRels.DeleteAccount, "POST")
                ]
            };
    }
}
