using System.Net;
using System.Text.Json;
using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogLoaderTests
{
    private const string BaseUrl = "https://localhost:5002/";

    private static readonly string ResolvedEntriesUri = BaseUrl.TrimEnd('/') + StubDiscoveryCache.HrefFor(Rels.CatalogEntries);

    private static readonly string ResolvedCategoriesUri =
        BaseUrl.TrimEnd('/') + StubDiscoveryCache.HrefFor(Rels.CatalogCategories);

    [Fact]
    public async Task LoadEntriesAsync_GetsTheAdvertisedHrefWithTheOptionsAndReadsEveryColumn()
    {
        // Arrange
        CatalogEntryListItemResponse entry = new(
            1879049233, "Deed", "Stout-axe Lore", "Lore", 50,
            new CatalogEntryProgressResponse(TotalSlots: 9, Approved: 4, Draft: 2, NeedsReview: 1, Untranslated: 2, MissingSlots: 3));
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, Json(
            new PaginationResponse<CatalogEntryListItemResponse> { Items = [entry], Page = 2, PageSize = 25, TotalCount = 26 }));
        CatalogLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries), CreateClient(handler));

        // Act
        ApiResult<PaginationResponse<CatalogEntryListItemResponse>> result = await loader.LoadEntriesAsync(
            new ListCatalogEntriesRequest("Deed", "Lore", "Stout & axe", CatalogEntryProgressFilter.InProgress, "name:desc", 2, 25));

        // Assert
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.AbsoluteUri.ShouldBe(
            $"{ResolvedEntriesUri}?kind=Deed&category=Lore&search=Stout%20%26%20axe&progress=InProgress"
            + "&sort=name%3Adesc&page=2&pageSize=25");
        CatalogEntryListItemResponse loaded = result.Value.Items.ShouldHaveSingleItem();
        (loaded.Did, loaded.Kind, loaded.Name, loaded.Category, loaded.Level, loaded.Progress)
            .ShouldBe((entry.Did, entry.Kind, entry.Name, entry.Category, entry.Level, entry.Progress));
    }

    [Fact]
    public async Task LoadCategoriesAsync_GetsTheAdvertisedHrefWithTheKind()
    {
        // Arrange
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK, Json(new CollectionResponse<string> { Items = ["Lore", "Slayer"] }));
        CatalogLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.CatalogCategories), CreateClient(handler));

        // Act
        ApiResult<CollectionResponse<string>> result =
            await loader.LoadCategoriesAsync(new ListCatalogCategoriesRequest("Deed"));

        // Assert
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.AbsoluteUri.ShouldBe($"{ResolvedCategoriesUri}?kind=Deed");
        result.Value.Items.ShouldBe(["Lore", "Slayer"]);
    }

    [Fact]
    public async Task LoadEntriesAsync_WhenTheRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        CatalogLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.CatalogCategories), CreateClient(handler));

        ApiResult<PaginationResponse<CatalogEntryListItemResponse>> result =
            await loader.LoadEntriesAsync(new ListCatalogEntriesRequest());

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task LoadCategoriesAsync_WhenTheRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        CatalogLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries), CreateClient(handler));

        ApiResult<CollectionResponse<string>> result = await loader.LoadCategoriesAsync(new ListCatalogCategoriesRequest());

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task LoadCategoriesAsync_WithNoRequest_Throws()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        CatalogLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.CatalogCategories), CreateClient(handler));

        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            async () => await loader.LoadCategoriesAsync(null!));

        exception.ParamName.ShouldBe("request");
    }

    [Fact]
    public async Task LoadEntriesAsync_WithNoRequest_Throws()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        CatalogLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries), CreateClient(handler));

        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            async () => await loader.LoadEntriesAsync(null!));

        exception.ParamName.ShouldBe("request");
    }

    private static string Json<T>(T answer) => JsonSerializer.Serialize(answer, JsonSerializerOptions.Web);

    private static TranslationSystemClient CreateClient(StubHttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(BaseUrl) });
}
