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
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogLoaderTests
{
    private const string BaseUrl = "https://localhost:5002/";

    private const string BulkApproveHref = "https://tms.example/api/v1/translations/approve";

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

    [Theory]
    [InlineData("Quest", 1879048439, "Quest/1879048439")]
    [InlineData("deed", -7, "deed/-7")]
    [InlineData("typed/by a?reader", 7, "typed%2Fby%20a%3Freader/7")]
    public async Task LoadEntryAsync_GetsTheEntryUnderTheAdvertisedHref(string kind, int did, string expectedEnd)
    {
        // Arrange
        CatalogEntryDetailResponse entry = new(
            1879048439, "Quest", "The Bird and Baby", "Shire", 7, new CatalogEntryProgressResponse(1, 0, 0, 0, 1, 0),
            [new CatalogTextSlotResponse(0, "Name", null, 620756992, 1001, Translation: null)]);
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, Json(entry));
        CatalogLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries), CreateClient(handler));

        // Act
        ApiResult<CatalogEntryDetailResponse> result = await loader.LoadEntryAsync(kind, did);

        // Assert
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.AbsoluteUri.ShouldBe($"{ResolvedEntriesUri}/{expectedEnd}");
        (result.Value.Name, result.Value.Slots.ShouldHaveSingleItem().Role).ShouldBe(("The Bird and Baby", "Name"));
    }

    [Fact]
    public async Task LoadEntryAsync_WhenTheRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        CatalogLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.CatalogCategories), CreateClient(handler));

        ApiResult<CatalogEntryDetailResponse> result = await loader.LoadEntryAsync("Quest", 1879048439);

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Theory]
    [InlineData(1, "1")]
    [InlineData(100, "100")]
    [InlineData(101, "100,1")]
    [InlineData(243, "100,100,43")]
    public async Task ApproveAsync_SendsEveryItemOnceInPartsTheApiTakes(int count, string expectedParts)
    {
        // Arrange
        BulkApproveTranslationItem[] items = Items(count);
        List<BulkApproveTranslationsRequest> sent = [];
        CatalogLoader loader = CreateApprovingLoader(sent, request => ApiResult.Success(
            new BulkApproveTranslationsResponse(request.Items.Count, request.Items.Count - 1, 1)));

        // Act
        CatalogApprovalResult result = await loader.ApproveAsync(BulkApproveHref, items);

        // Assert
        string.Join(',', sent.Select(request => request.Items.Count)).ShouldBe(expectedParts);
        sent.SelectMany(request => request.Items).ShouldBe(items);
        result.ShouldBe(new CatalogApprovalResult(count - sent.Count, sent.Count, Problem: null));
    }

    [Fact]
    public async Task ApproveAsync_WhenAPartFails_StopsThereAndKeepsTheCountsOfThePartsBefore()
    {
        // Arrange
        ProblemDetails outage = new() { Status = 503 };
        List<BulkApproveTranslationsRequest> sent = [];
        CatalogLoader loader = CreateApprovingLoader(sent, _ => sent.Count == 1
            ? ApiResult.Success(new BulkApproveTranslationsResponse(100, 97, 3))
            : ApiResult.Failure<BulkApproveTranslationsResponse>(outage));

        // Act
        CatalogApprovalResult result = await loader.ApproveAsync(BulkApproveHref, Items(243));

        // Assert
        sent.Count.ShouldBe(2);
        result.ShouldBe(new CatalogApprovalResult(97, 3, outage));
        result.AnyPartAnswered.ShouldBeTrue();
    }

    [Fact]
    public async Task ApproveAsync_WhenAPartFailsAfterOneThatOnlySkippedRows_ReportsThatAPartWasAnswered()
    {
        // Arrange
        ProblemDetails outage = new() { Status = 503 };
        List<BulkApproveTranslationsRequest> sent = [];
        CatalogLoader loader = CreateApprovingLoader(sent, _ => sent.Count == 1
            ? ApiResult.Success(new BulkApproveTranslationsResponse(100, 0, 100))
            : ApiResult.Failure<BulkApproveTranslationsResponse>(outage));

        // Act
        CatalogApprovalResult result = await loader.ApproveAsync(BulkApproveHref, Items(101));

        // Assert
        result.ShouldBe(new CatalogApprovalResult(0, 100, outage));
        result.AnyPartAnswered.ShouldBeTrue();
    }

    [Fact]
    public async Task ApproveAsync_WhenTheFirstPartFails_ReportsThatNoPartWasAnswered()
    {
        // Arrange
        ProblemDetails outage = new() { Status = 503 };
        List<BulkApproveTranslationsRequest> sent = [];
        CatalogLoader loader = CreateApprovingLoader(
            sent, _ => ApiResult.Failure<BulkApproveTranslationsResponse>(outage));

        // Act
        CatalogApprovalResult result = await loader.ApproveAsync(BulkApproveHref, Items(243));

        // Assert
        sent.ShouldHaveSingleItem();
        result.ShouldBe(new CatalogApprovalResult(0, 0, outage));
        result.AnyPartAnswered.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ApproveAsync_WithNoHref_Throws(string? bulkApproveHref)
    {
        CatalogLoader loader = CreateApprovingLoader([], request => ApiResult.Success(
            new BulkApproveTranslationsResponse(request.Items.Count, request.Items.Count, 0)));

        ArgumentException exception = await Should.ThrowAsync<ArgumentException>(
            async () => await loader.ApproveAsync(bulkApproveHref!, Items(1)));

        exception.ParamName.ShouldBe("bulkApproveHref");
    }

    [Fact]
    public async Task ApproveAsync_WithNoItems_Throws()
    {
        CatalogLoader loader = CreateApprovingLoader([], request => ApiResult.Success(
            new BulkApproveTranslationsResponse(request.Items.Count, request.Items.Count, 0)));

        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            async () => await loader.ApproveAsync(BulkApproveHref, null!));

        exception.ParamName.ShouldBe("items");
    }

    private static BulkApproveTranslationItem[] Items(int count) =>
        [.. Enumerable.Range(1, count).Select(number => new BulkApproveTranslationItem(
            Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UnixEpoch.AddSeconds(number)))];

    private static CatalogLoader CreateApprovingLoader(
        List<BulkApproveTranslationsRequest> sent,
        Func<BulkApproveTranslationsRequest, ApiResult<BulkApproveTranslationsResponse>> answer)
    {
        ITranslationSystemClient client = Substitute.For<ITranslationSystemClient>();
        client
            .PostApiResultAsync<BulkApproveTranslationsResponse>(BulkApproveHref, Arg.Any<object>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                BulkApproveTranslationsRequest request = call.ArgAt<object>(1).ShouldBeOfType<BulkApproveTranslationsRequest>();
                sent.Add(request);
                return answer(request);
            });

        return new CatalogLoader(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries), client);
    }

    private static string Json<T>(T answer) => JsonSerializer.Serialize(answer, JsonSerializerOptions.Web);

    private static TranslationSystemClient CreateClient(StubHttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(BaseUrl) });
}
