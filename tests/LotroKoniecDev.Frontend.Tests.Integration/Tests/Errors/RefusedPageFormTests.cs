using System.Globalization;
using System.Net;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Errors;

/// <summary>
/// #1562: Blazor refuses a page's form post before any page runs, with a 400 that names a content type and
/// has no body. The reader must still get the bad request page. Each token test names a form its page
/// really draws, because a post for any other form is a 400 too.
/// </summary>
public sealed class RefusedPageFormTests : IClassFixture<ProductionFrontendFactory>
{
    private const string OtherSubject = "22222222-2222-2222-2222-222222222222";
    private const string SomeId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string CatalogEntryPage = "/catalog/Quest/1879048439";
    private const string ApproveEntryForm = "approve-entry";
    private const string BadRequestTitle = "<title>Nieprawidłowe żądanie — lotro-translator.pl</title>";

    /// <summary>A form takes 1,024 fields (spec 0008).</summary>
    private const int MoreFieldsThanAFormTakes = 1_025;

    private readonly ProductionFrontendFactory _factory;

    [Theory]
    [InlineData("/import-export", "catalog-import")]
    [InlineData("/import-export", "import-export")]
    [InlineData("/game-versions", "register-version")]
    [InlineData("/glossary", "add-term")]
    [InlineData("/translations", "bulk-approve")]
    [InlineData("/translations", $"inline-save-{SomeId}")]
    [InlineData(CatalogEntryPage, ApproveEntryForm)]
    [InlineData($"/editor/{SomeId}", "save-translation")]
    [InlineData("/account/change-email", "change-email")]
    [InlineData("/account/change-password", "change-password")]
    [InlineData("/account/delete", "delete-account")]
    [InlineData("/admin/accounts", $"grant-reviewer-{SomeId}")]
    public async Task Post_APageFormWithATokenOfAnotherAccount_ShowsTheBadRequestPage(string path, string formName)
    {
        // Arrange: the form comes from one account, and another account signed in later in a second tab.
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(_factory);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        browser.SetCookie(SignedInSession.CookieName, SignedInSession.ProtectedTicket(_factory, OtherSubject));

        // Act
        using HttpResponseMessage response = await browser.SendAsync(FormPost(path, formName, antiforgeryToken));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain(BadRequestTitle);
    }

    /// <summary>The post has no antiforgery cookie and no form token, as after the cookie was deleted.</summary>
    [Theory]
    [InlineData("/import-export", "catalog-import")]
    [InlineData("/import-export", "import-export")]
    [InlineData("/game-versions", "register-version")]
    [InlineData("/glossary", "add-term")]
    [InlineData("/translations", "bulk-approve")]
    [InlineData("/translations", $"inline-save-{SomeId}")]
    [InlineData(CatalogEntryPage, ApproveEntryForm)]
    [InlineData($"/editor/{SomeId}", "save-translation")]
    [InlineData("/account/change-email", "change-email")]
    [InlineData("/account/change-password", "change-password")]
    [InlineData("/account/delete", "delete-account")]
    [InlineData("/admin/accounts", $"grant-reviewer-{SomeId}")]
    public async Task Post_APageFormWithNoToken_ShowsTheBadRequestPage(string path, string formName)
    {
        // Arrange
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(_factory);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(FormPost(path, formName, antiforgeryToken: null));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain(BadRequestTitle);
    }

    [Fact]
    public async Task Post_AFormThePageDoesNotHave_ShowsTheBadRequestPage()
    {
        // Arrange: the token is good, so only the form's name is wrong. Blazor draws the page before it refuses.
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(_factory);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage response = await browser.SendAsync(FormPost("/terms", "no-such-form", antiforgeryToken));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain(BadRequestTitle);
    }

    [Fact]
    public async Task Post_MoreFieldsThanAFormTakes_ShowsTheBadRequestPage()
    {
        // Arrange: the token and the form's name are good, so only the number of fields is wrong.
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(_factory);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        KeyValuePair<string, string>[] moreFields =
        [
            .. Enumerable.Range(0, MoreFieldsThanAFormTakes)
                .Select(index => KeyValuePair.Create(string.Create(CultureInfo.InvariantCulture, $"f{index}"), "x"))
        ];

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            FormPost(CatalogEntryPage, ApproveEntryForm, antiforgeryToken, moreFields));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain(BadRequestTitle);
    }

    /// <summary>A good answer with no body keeps the type it names. Only an error answer loses it.</summary>
    [Fact]
    public async Task Head_AStaticFile_KeepsItsContentType()
    {
        // Arrange
        using CookieJarBrowser browser = new(_factory);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/favicon.ico"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("image/x-icon");
    }

    public RefusedPageFormTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private static HttpRequestMessage FormPost(
        string path,
        string formName,
        string? antiforgeryToken,
        params KeyValuePair<string, string>[] moreFields)
    {
        List<KeyValuePair<string, string>> form = [KeyValuePair.Create("_handler", formName), .. moreFields];
        if (antiforgeryToken is not null)
        {
            form.Add(KeyValuePair.Create("__RequestVerificationToken", antiforgeryToken));
        }

        return new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
    }
}
