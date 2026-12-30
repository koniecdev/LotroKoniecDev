using System.Net;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Catalog;

/// <summary>
/// The addresses of the page of one catalog entry on the real host: only the host shows the status of an answer.
/// </summary>
public sealed class CatalogEntryPageTests : IClassFixture<ProductionFrontendFactory>
{
    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_AnEntry_ShowsItsPage()
    {
        // Arrange
        using OneCatalogEntryTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(OneCatalogEntryTranslationSystem.PagePath);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()).ShouldContain("<h1>The Bird and Baby</h1>");
    }

    [Theory]
    [InlineData("/catalog/Quest/1")]
    [InlineData("/catalog/Quest/-1")]
    [InlineData("/catalog/Hobbit/1879048439")]
    [InlineData("/catalog/a%2Fb/1879048439")]
    [InlineData("/catalog/%252E%252E/1879048439")]
    [InlineData("/catalog/%25252E%25252E/1879048439")]
    [InlineData("/catalog/..%5C../1879048439")]
    [InlineData("/catalog/Quest/99999999999")]
    [InlineData("/catalog/Quest/abc")]
    public async Task Get_AnAddressOfNoEntry_AnswersARealNotFoundWithTheSitesPage(string address)
    {
        // Arrange
        using OneCatalogEntryTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(address);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        string page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        page.ShouldContain("<h1>Strony nie znaleziono</h1>");
        page.ShouldNotContain("Wpis katalogu");

        // The kind is text a reader typed. It must never lead the call to another address of the API.
        translationSystem.Reads.ShouldAllBe(read => read.StartsWith("https://tms.staging.invalid/advertised/catalog-entries/", StringComparison.Ordinal));
    }

    public CatalogEntryPageTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }
}
