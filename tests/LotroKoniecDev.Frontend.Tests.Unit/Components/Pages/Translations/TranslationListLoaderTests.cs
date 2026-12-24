using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Translations;

public sealed class TranslationListLoaderTests
{
    private const string BaseUrl = "https://localhost:5002/";

    private static readonly string ResolvedTranslationsUri =
        BaseUrl.TrimEnd('/') + StubDiscoveryCache.HrefFor(Rels.Translations);

    private static readonly string SavedRowTextHref =
        $"{BaseUrl}api/v1/translations/0192a000-0000-7000-8000-000000000002/translated-text";

    // The same JSON options as HttpClientApiExtensions.
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task LoadAsync_WhenApiReturnsAPage_DeserializesEveryColumnTheTableRenders()
    {
        TranslationListItemResponse item = new(
            TranslationId.Create(Guid.Parse("0192a000-0000-7000-8000-000000000001")),
            FileId: 620756992,
            GossipId: 1001,
            SourceText: "Welcome to Middle-earth!",
            TranslatedText: "Witaj w Śródziemiu!",
            Status: TranslationStatus.Approved,
            Submitter: new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
            UpdatedAt: DateTimeOffset.UtcNow);
        TranslationListLoader loader = CreateLoader(PageOf([item], page: 1, pageSize: 50, totalCount: 1), out _);

        ApiResult<PaginationResponse<TranslationListItemResponse>> result =
            await loader.LoadAsync(TranslationListQuery.From(null, null, 1));

        result.IsSuccess.ShouldBeTrue();
        TranslationListItemResponse loaded = result.Value.Items.ShouldHaveSingleItem();
        loaded.FileId.ShouldBe(620756992);
        loaded.GossipId.ShouldBe(1001);
        loaded.SourceText.ShouldBe("Welcome to Middle-earth!");
        loaded.TranslatedText.ShouldBe("Witaj w Śródziemiu!");
        loaded.Status.ShouldBe(TranslationStatus.Approved);
        loaded.Id.Value.ShouldBe(Guid.Parse("0192a000-0000-7000-8000-000000000001"));
    }

    [Fact]
    public async Task LoadAsync_WithNoFilters_QueriesTheAdvertisedTranslationsHrefWithDefaultPagingAndNoLanguage()
    {
        TranslationListLoader loader = CreateLoader(EmptyPage(), out StubHttpMessageHandler handler);

        await loader.LoadAsync(TranslationListQuery.From(null, null, 1));

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        string requestUri = handler.LastRequest.RequestUri!.ToString();
        requestUri.ShouldStartWith($"{ResolvedTranslationsUri}?");
        requestUri.ShouldNotContain("lang=");
        requestUri.ShouldContain("page=1");
        requestUri.ShouldContain($"pageSize={TranslationListQuery.DefaultPageSize}");
    }

    [Fact]
    public async Task LoadAsync_WithSearchTerm_ForwardsTheSearchQueryParameter()
    {
        TranslationListLoader loader = CreateLoader(EmptyPage(), out StubHttpMessageHandler handler);

        await loader.LoadAsync(TranslationListQuery.From(search: "Gandalf", status: null, page: 1));

        handler.LastRequest!.RequestUri!.ToString().ShouldContain("search=Gandalf");
    }

    [Fact]
    public async Task LoadAsync_WithStatusFilter_ForwardsTheStatusQueryParameter()
    {
        TranslationListLoader loader = CreateLoader(EmptyPage(), out StubHttpMessageHandler handler);

        await loader.LoadAsync(TranslationListQuery.From(search: null, status: "NeedsReview", page: 1));

        handler.LastRequest!.RequestUri!.ToString().ShouldContain("status=NeedsReview");
    }

    [Fact]
    public async Task LoadAsync_OnAFurtherPage_ForwardsThePageNumber()
    {
        TranslationListLoader loader = CreateLoader(EmptyPage(), out StubHttpMessageHandler handler);

        await loader.LoadAsync(TranslationListQuery.From(search: null, status: null, page: 4));

        handler.LastRequest!.RequestUri!.ToString().ShouldContain("page=4");
    }

    [Fact]
    public async Task LoadAsync_PastTheLastPage_SucceedsWithNoItemsSoThePageShowsTheEmptyState()
    {
        // A page past the end comes back empty, which is not a failure.
        TranslationListLoader loader = CreateLoader(
            PageOf([], page: 99, pageSize: 50, totalCount: 120),
            out StubHttpMessageHandler handler);

        ApiResult<PaginationResponse<TranslationListItemResponse>> result =
            await loader.LoadAsync(TranslationListQuery.From(search: null, status: null, page: 99));

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.ShouldBeEmpty();
        result.Value.Page.ShouldBe(99);
        handler.LastRequest!.RequestUri!.ToString().ShouldContain("page=99");
    }

    [Fact]
    public async Task LoadAsync_WhenApiFails_ReturnsFailureWithProblemDetails()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.BadRequest,
            """{ "title": "Nieobsługiwany język", "status": 400 }""");
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<PaginationResponse<TranslationListItemResponse>> result =
            await loader.LoadAsync(TranslationListQuery.From(null, null, 1));

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails.ShouldNotBeNull();
        result.ProblemDetails!.Status.ShouldBe(400);
    }

    [Fact]
    public async Task LoadAsync_WhenTheTranslationsRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Progress), CreateClient(handler));

        ApiResult<PaginationResponse<TranslationListItemResponse>> result =
            await loader.LoadAsync(TranslationListQuery.From(null, null, 1));

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task LoadAsync_WhenDiscoveryIsUnavailable_PassesThatProblemThrough()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        TranslationListLoader loader = new(StubDiscoveryCache.Unavailable(), CreateClient(handler));

        ApiResult<PaginationResponse<TranslationListItemResponse>> result =
            await loader.LoadAsync(TranslationListQuery.From(null, null, 1));

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(503);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task BulkApproveAsync_PostsTheSelectedItemsToTheHref_AndReturnsTheSummary()
    {
        BulkApproveTranslationItem first = new(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        BulkApproveTranslationItem second = new(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(new BulkApproveTranslationsResponse(2, 2, 0), ApiJsonOptions));
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<BulkApproveTranslationsResponse> result =
            await loader.BulkApproveAsync("/api/v1/translations/approve", [first, second]);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Approved.ShouldBe(2);
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.ToString().ShouldEndWith("/api/v1/translations/approve");
        handler.LastRequestBody.ShouldNotBeNull();
        handler.LastRequestBody!.ShouldContain(first.Id.ToString());
        handler.LastRequestBody.ShouldContain(first.ProposalId.ToString());
        handler.LastRequestBody.ShouldContain(second.Id.ToString());
        handler.LastRequestBody.ShouldContain(second.ProposalId.ToString());
    }

    [Fact]
    public async Task BulkApproveAsync_WhenApiRejectsTheBatch_ReturnsFailureWithProblemDetails()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.BadRequest,
            """{ "title": "Za dużo pozycji", "status": 400 }""");
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<BulkApproveTranslationsResponse> result =
            await loader.BulkApproveAsync(
                "/api/v1/translations/approve", [new BulkApproveTranslationItem(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch)]);

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails.ShouldNotBeNull();
        result.ProblemDetails!.Status.ShouldBe(400);
    }

    [Fact]
    public async Task SaveAsync_ReadsThePostedRowAndPutsTheTextToTheUpsertHrefItOffers()
    {
        // #1493: the list does not load on that post. The row is read at its own address and offers the
        // address of its text (#1588).
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(SavedRow(offersItsSave: true), ApiJsonOptions),
            HttpStatusCode.OK,
            JsonSerializer.Serialize(SavedRow(offersItsSave: true), ApiJsonOptions));
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<TranslationDetailResponse> result =
            await loader.SaveAsync(SavedRow(offersItsSave: true).Id, "Masz <--DO_NOT_TOUCH!--> złota");

        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.ShouldBe(SavedRow(offersItsSave: true).Id);
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Put);
        handler.LastRequest.RequestUri!.ToString().ShouldBe(SavedRowTextHref);
        // System.Text.Json escapes '<', '>' and non-ASCII, so only a round trip can compare the text.
        JsonSerializer.Deserialize<SaveTranslatedTextRequest>(handler.LastRequestBody!, ApiJsonOptions)
            .ShouldBe(new SaveTranslatedTextRequest("Masz <--DO_NOT_TOUCH!--> złota"));
    }

    [Fact]
    public async Task SaveAsync_ReadsThePostedRowAtItsDetailAddress()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.ServiceUnavailable,
            """{ "status": 503 }""");
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        await loader.SaveAsync(SavedRow(offersItsSave: true).Id, "x");

        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.ToString()
            .ShouldBe($"{ResolvedTranslationsUri}/{SavedRow(offersItsSave: true).Id.Value}");
    }

    [Fact]
    public async Task SaveAsync_WhenThePostedRowCannotBeRead_PassesTheLoadProblemOnAndSendsNoSave()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.ServiceUnavailable,
            """{ "status": 503 }""");
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<TranslationDetailResponse> result = await loader.SaveAsync(SavedRow(offersItsSave: true).Id, "x");

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(503);
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
    }

    [Fact]
    public async Task SaveAsync_WhenTheRowOffersNoSave_FailsWithTheRemovedRowRefusalAndSendsNoSave()
    {
        // The row has something to translate, so only a removal can have dropped the link. The website gives the
        // API's own 422.
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(SavedRow(offersItsSave: false), ApiJsonOptions));
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<TranslationDetailResponse> result = await loader.SaveAsync(SavedRow(offersItsSave: false).Id, "x");

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(422);
        result.ProblemDetails.Extensions[ApiProblemCopy.ErrorCodeExtensionKey].ShouldBe(ApiProblemCopy.CannotEditRemovedCode);
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
    }

    [Fact]
    public async Task SaveAsync_WhenTheRowHasNothingToTranslate_FailsWithThatRefusalAndSendsNoSave()
    {
        // Never the refusal for a removed row: this text is still in the game (#1421).
        TranslationDetailResponse row = SavedRow(offersItsSave: false) with { Status = TranslationStatus.NothingToTranslate };
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(row, ApiJsonOptions));
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<TranslationDetailResponse> result = await loader.SaveAsync(row.Id, "x");

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(422);
        result.ProblemDetails.Extensions[ApiProblemCopy.ErrorCodeExtensionKey]
            .ShouldBe(ApiProblemCopy.CannotEditNothingToTranslateCode);
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
    }

    [Fact]
    public async Task SaveAsync_WhenTheTranslationsRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.BulkApprove), CreateClient(handler));

        ApiResult<TranslationDetailResponse> result = await loader.SaveAsync(SavedRow(offersItsSave: true).Id, "x");

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task SaveAsync_WhenTheApiRefusesTheSave_ReturnsFailureWithProblemDetails()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(SavedRow(offersItsSave: true), ApiJsonOptions),
            HttpStatusCode.TooManyRequests,
            """{ "title": "Too many saves", "status": 429 }""");
        TranslationListLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<TranslationDetailResponse> result = await loader.SaveAsync(SavedRow(offersItsSave: true).Id, "x");

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(429);
    }

    private static TranslationDetailResponse SavedRow(bool offersItsSave) =>
        new(
            TranslationId.Create(Guid.Parse("0192a000-0000-7000-8000-000000000002")),
            FileId: 620756992,
            GossipId: 1002,
            SourceText: "You have <--DO_NOT_TOUCH!--> gold",
            ArgsOrder: "1",
            ArgsId: "1",
            TranslatedText: "Masz <--DO_NOT_TOUCH!--> złota",
            PreviousSourceText: null,
            Submitter: null,
            Approver: null,
            TranslationStatus.Draft,
            CreatedAt: DateTimeOffset.UnixEpoch,
            UpdatedAt: DateTimeOffset.UnixEpoch)
        {
            Links = offersItsSave ? [new LinkDto(SavedRowTextHref, Rels.Upsert, "PUT")] : []
        };

    private static PaginationResponse<TranslationListItemResponse> EmptyPage() =>
        PageOf([], page: 1, pageSize: 50, totalCount: 0);

    private static PaginationResponse<TranslationListItemResponse> PageOf(
        IReadOnlyCollection<TranslationListItemResponse> items,
        int page,
        int pageSize,
        int totalCount) =>
        new()
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };

    private static TranslationListLoader CreateLoader(
        PaginationResponse<TranslationListItemResponse> page,
        out StubHttpMessageHandler handler)
    {
        handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(page, ApiJsonOptions));
        return new TranslationListLoader(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));
    }

    private static ITranslationSystemClient CreateClient(StubHttpMessageHandler handler)
    {
        HttpClient httpClient = new(handler)
        {
            BaseAddress = new Uri(BaseUrl)
        };
        return new TranslationSystemClient(httpClient);
    }
}
