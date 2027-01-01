using System.Net;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Dashboard;

/// <summary>
/// „Panel” with the progress of the catalog (#372) on the real host, which sends the page in parts.
/// </summary>
public sealed class DashboardPageTests : IClassFixture<ProductionFrontendFactory>
{
    private const string PagePath = "/dashboard";
    private const string SectionHeading = "<h2>Postęp w katalogu</h2>";
    private const string FailureSentence = "Postęp w katalogu jest chwilowo niedostępny — odśwież stronę za chwilę.";

    /// <summary>The first of the four numbers at the top, as <see cref="DashboardTranslationSystem"/> answers it.</summary>
    private const string FirstNumber = """<span class="num ">4</span>""";

    private static readonly CatalogCategoryGroupResponse Angmar = new(
        CatalogCategoryGroup.Zones,
        [
            new CatalogCategoryRowResponse(
                "Angmar", CatalogLevelRange.UpTo50, 43, 50,
                [new CatalogCategoryNumbersResponse("Quest", null, 209, 12, 100), new CatalogCategoryNumbersResponse("Deed", null, 127, 0, 300)],
                [])
        ]);

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_WithACatalog_ShowsItsSumsUnderTheNumbers()
    {
        // Arrange
        using DashboardTranslationSystem translationSystem = new() { CatalogAnswer = () => Task.FromResult(Catalog(Angmar)) };

        // Act
        string page = await LoadAsync(translationSystem);

        // Assert
        page.ShouldContain(FirstNumber);
        page.ShouldContain(SectionHeading);
        page.ShouldContain("""href="/catalog#range-UpTo50">""");
        page.ShouldContain("Zadania i czyny: 336");
        page.ShouldNotContain(FailureSentence);
    }

    [Fact]
    public async Task Get_WithAnEmptyCatalog_ShowsThePageWithoutTheSection()
    {
        // Arrange
        using DashboardTranslationSystem translationSystem = new() { CatalogAnswer = () => Task.FromResult(Catalog()) };

        // Act
        string page = await LoadAsync(translationSystem);

        // Assert
        page.ShouldContain(FirstNumber);
        page.ShouldNotContain("Postęp w katalogu");
    }

    [Fact]
    public async Task Get_WhenTheCatalogNumbersFail_KeepsTheRestOfThePageAndSaysSo()
    {
        // Arrange
        using DashboardTranslationSystem translationSystem = new()
        {
            CatalogAnswer = () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
        };

        // Act
        string page = await LoadAsync(translationSystem);

        // Assert
        page.ShouldContain(FirstNumber);
        page.ShouldContain("Postęp zatwierdzania");
        page.ShouldContain(FailureSentence);
    }

    [Fact]
    public async Task Get_WhileTheApiStillCountsTheCatalog_SendsTheNumbersFirst()
    {
        // Arrange
        TaskCompletionSource<HttpResponseMessage> catalog = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using DashboardTranslationSystem translationSystem = new() { CatalogAnswer = () => catalog.Task };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using HttpClient client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false,
            BaseAddress = new Uri("https://localhost")
        });
        using HttpRequestMessage request = new(HttpMethod.Get, PagePath);
        request.Headers.Add("Cookie", $"{SignedInSession.CookieName}={SignedInSession.ProtectedTicket(host)}");
        // Only a guard against a hung run: the numbers come long before it.
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        string beforeTheCatalog;
        string rest;

        try
        {
            // Act
            using HttpResponseMessage response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            using StreamReader body = new(await response.Content.ReadAsStreamAsync(timeout.Token));
            beforeTheCatalog = await StreamedPage.ReadUntilAsync(body, FirstNumber, timeout.Token);
            catalog.SetResult(Catalog(Angmar));
            rest = await body.ReadToEndAsync(timeout.Token);
        }
        finally
        {
            catalog.TrySetCanceled(CancellationToken.None);
        }

        // Assert
        WebUtility.HtmlDecode(beforeTheCatalog).ShouldNotContain("Postęp w katalogu");
        WebUtility.HtmlDecode(rest).ShouldContain(SectionHeading);
    }

    public DashboardPageTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private static HttpResponseMessage Catalog(params CatalogCategoryGroupResponse[] groups) =>
        StubAnswers.HateoasJson(new CollectionResponse<CatalogCategoryGroupResponse> { Items = groups });

    private WebApplicationFactory<Program> CreateHost(DashboardTranslationSystem translationSystem) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddHttpClient(DashboardTranslationSystem.ClientName)
                .ConfigurePrimaryHttpMessageHandler(() => translationSystem)));

    private async Task<string> LoadAsync(DashboardTranslationSystem translationSystem)
    {
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        using HttpResponseMessage response = await browser.GetAsync(PagePath);

        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }
}
