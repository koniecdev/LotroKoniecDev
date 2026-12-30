using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

public sealed class TranslationEditorLoaderTests
{
    private const string BaseUrl = "https://localhost:5002/";

    // Unusual hrefs, so the assertions prove the loader follows the server's link (#158).
    private const string UpsertHref = "https://tms.example/hateoas/translations";
    private const string ApproveHref = "https://tms.example/hateoas/translations/abc/approve";

    private static readonly Guid TranslationGuid = Guid.Parse("0192a000-0000-7000-8000-000000000042");
    private static readonly string ResolvedTranslationsUri =
        BaseUrl.TrimEnd('/') + StubDiscoveryCache.HrefFor(Rels.Translations);

    // The same JSON options as HttpClientApiExtensions.
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task LoadAsync_WhenApiReturnsTheRow_DeserializesEveryFieldTheEditorRenders()
    {
        TranslationDetailResponse detail = DetailFixture();
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(detail, ApiJsonOptions),
            out _);

        ApiResult<TranslationDetailResponse> result =
            await loader.LoadAsync(TranslationId.Create(TranslationGuid));

        result.IsSuccess.ShouldBeTrue();
        TranslationDetailResponse loaded = result.Value;
        loaded.Id.Value.ShouldBe(TranslationGuid);
        loaded.FileId.ShouldBe(620756992);
        loaded.GossipId.ShouldBe(1002);
        loaded.SourceText.ShouldBe("You have <--DO_NOT_TOUCH!--> gold");
        loaded.TranslatedText.ShouldBe("Masz <--DO_NOT_TOUCH!--> złota");
        loaded.PreviousSourceText.ShouldBe("You had <--DO_NOT_TOUCH!--> gold");
        loaded.Status.ShouldBe(TranslationStatus.NeedsReview);
        loaded.Submitter!.DisplayName.ShouldBe("Frodo");
    }

    [Fact]
    public async Task LoadAsync_WhenTheTranslationsRelIsAdvertised_AppendsTheIdToThatHref()
    {
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(DetailFixture(), ApiJsonOptions),
            out StubHttpMessageHandler handler);

        await loader.LoadAsync(TranslationId.Create(TranslationGuid));

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.ToString()
            .ShouldBe($"{ResolvedTranslationsUri}/{TranslationGuid}");
    }

    [Fact]
    public async Task LoadAsync_WhenRowIsMissing_ReturnsFailureWithProblemDetails()
    {
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.NotFound,
            """{ "title": "Nie znaleziono tłumaczenia", "status": 404 }""",
            out _);

        ApiResult<TranslationDetailResponse> result =
            await loader.LoadAsync(TranslationId.Create(TranslationGuid));

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(404);
    }

    [Fact]
    public async Task SaveAsync_PutsTheRequestBodyAndTheSeenTagToTheProvidedUpsertHref()
    {
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(DetailFixture(), ApiJsonOptions),
            out StubHttpMessageHandler handler);
        SaveTranslatedTextRequest request = new("Masz <--DO_NOT_TOUCH!--> złota");

        await loader.SaveAsync(UpsertHref, request, "\"abc\"");

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Put);
        handler.LastRequest.RequestUri!.ToString().ShouldBe(UpsertHref);
        handler.LastRequest.Headers.IfMatch.ToString().ShouldBe("\"abc\"");
        handler.LastRequestBody.ShouldNotBeNull();
        // System.Text.Json escapes '<', '>' and non-ASCII, so only a round trip can compare the text.
        JsonSerializer.Deserialize<SaveTranslatedTextRequest>(handler.LastRequestBody!, ApiJsonOptions)
            .ShouldBe(new SaveTranslatedTextRequest("Masz <--DO_NOT_TOUCH!--> złota"));
    }

    [Fact]
    public async Task SaveAsync_OnSuccess_DeserializesTheUpdatedRow()
    {
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(DetailFixture(), ApiJsonOptions),
            out _);

        ApiResult<TranslationDetailResponse> result =
            await loader.SaveAsync(UpsertHref, new SaveTranslatedTextRequest("x"), "\"abc\"");

        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.Value.ShouldBe(TranslationGuid);
    }

    [Fact]
    public async Task SaveAsync_WhenApiRejects_ReturnsFailureWithProblemDetails()
    {
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.UnprocessableEntity,
            """{ "title": "Tłumaczenie nie może być puste", "status": 422 }""",
            out _);

        ApiResult<TranslationDetailResponse> result =
            await loader.SaveAsync(UpsertHref, new SaveTranslatedTextRequest(""), "\"abc\"");

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(422);
    }

    [Fact]
    public async Task FillIdenticalAsync_PostsTheRequestBodyAndTheSeenTagToTheProvidedHref()
    {
        const string fillHref = "https://tms.example/hateoas/translations/abc/fill-identical";
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(new FillIdenticalTranslationsResponse(DetailFixture(), 2, true), ApiJsonOptions),
            out StubHttpMessageHandler handler);

        ApiResult<FillIdenticalTranslationsResponse> result =
            await loader.FillIdenticalAsync(fillHref, new FillIdenticalTranslationsRequest("Wlocznia"), "\"abc\"");

        result.Value.FilledCount.ShouldBe(2);
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.ToString().ShouldBe(fillHref);
        handler.LastRequest.Headers.IfMatch.ToString().ShouldBe("\"abc\"");
        handler.LastRequestBody.ShouldBe("""{"translatedText":"Wlocznia"}""");
    }

    [Fact]
    public async Task LoadSameSourceTextAsync_GetsTheProvidedHrefAndDeserializesThePanel()
    {
        const string sameSourceTextHref = "https://tms.example/hateoas/translations/abc/same-source-text";
        SameSourceTextTranslationsResponse panel = new(
            [
                new SameSourceTextItemResponse(
                    TranslationId.Create(TranslationGuid),
                    620756996,
                    127768437,
                    "Krzepki Topornik",
                    TranslationStatus.Draft,
                    new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"))
            ],
            TotalCount: 2,
            HasConflictingTranslations: true);
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(panel, ApiJsonOptions),
            out StubHttpMessageHandler handler);

        ApiResult<SameSourceTextTranslationsResponse> result = await loader.LoadSameSourceTextAsync(sameSourceTextHref);

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.ToString().ShouldBe(sameSourceTextHref);
        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalCount.ShouldBe(2);
        result.Value.HasConflictingTranslations.ShouldBeTrue();
        SameSourceTextItemResponse item = result.Value.Items.ShouldHaveSingleItem();
        item.TranslatedText.ShouldBe("Krzepki Topornik");
        item.Status.ShouldBe(TranslationStatus.Draft);
        item.Submitter!.DisplayName.ShouldBe("Frodo");
    }

    [Fact]
    public async Task LoadHistoryAsync_AsksTheProvidedHrefForThePageAndReadsAKindItDoesNotKnow()
    {
        // The answer of a newer API: an entry kind and fields this website has never heard of (spec 0014).
        const string historyHref = "https://tms.example/hateoas/translations/abc/history";
        const string answer = """
            {
              "items": [
                {
                  "kind": "status-change",
                  "createdAt": "2026-12-20T12:30:00+00:00",
                  "author": { "id": "0192a000-0000-7000-8000-000000000042", "displayName": "Admin" },
                  "statusChange": { "status": "ABrandNewStatus" }
                }
              ],
              "page": 3, "pageSize": 20, "totalCount": 41, "totalPages": 3,
              "links": []
            }
            """;
        TranslationEditorLoader loader = CreateLoader(HttpStatusCode.OK, answer, out StubHttpMessageHandler handler);

        ApiResult<PaginationResponse<TranslationHistoryEntryResponse>> result = await loader.LoadHistoryAsync(historyHref, page: 3);

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.ToString().ShouldBe($"{historyHref}?page=3&pageSize=20");
        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalCount.ShouldBe(41);
        TranslationHistoryEntryResponse entry = result.Value.Items.ShouldHaveSingleItem();
        entry.Kind.ShouldBe("status-change");
        entry.Author.DisplayName.ShouldBe("Admin");
        entry.Proposal.ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task LoadHistoryAsync_WithABlankHref_ThrowsAndAsksForNothing(string historyHref)
    {
        TranslationEditorLoader loader = CreateLoader(HttpStatusCode.OK, "{}", out StubHttpMessageHandler handler);

        await Should.ThrowAsync<ArgumentException>(() => loader.LoadHistoryAsync(historyHref, page: 1));

        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task LoadCatalogEntryAsync_GetsTheProvidedHrefAndReadsTheEntry()
    {
        const string catalogEntryHref = "https://tms.example/hateoas/catalog-entries/Quest/1879048439";
        CatalogEntryDetailResponse entry = new(
            1879048439, "Quest", "The Bird and Baby", "Shire", 7, new CatalogEntryProgressResponse(0, 0, 0, 0, 0, 0), []);
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.OK, JsonSerializer.Serialize(entry, ApiJsonOptions), out StubHttpMessageHandler handler);

        ApiResult<CatalogEntryDetailResponse> result = await loader.LoadCatalogEntryAsync(catalogEntryHref);

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.ToString().ShouldBe(catalogEntryHref);
        result.IsSuccess.ShouldBeTrue();
        result.Value.Name.ShouldBe("The Bird and Baby");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task LoadCatalogEntryAsync_WithABlankHref_ThrowsAndAsksForNothing(string catalogEntryHref)
    {
        TranslationEditorLoader loader = CreateLoader(HttpStatusCode.OK, "{}", out StubHttpMessageHandler handler);

        await Should.ThrowAsync<ArgumentException>(() => loader.LoadCatalogEntryAsync(catalogEntryHref));

        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task ApproveAsync_PostsTheProposalAndTheTimeThePageShowedToTheProvidedApproveHref()
    {
        TranslationEditorLoader loader = CreateLoader(HttpStatusCode.NoContent, string.Empty, out StubHttpMessageHandler handler);
        Guid proposalId = Guid.NewGuid();
        DateTimeOffset pageShowed = new(2026, 11, 28, 12, 0, 0, 123, TimeSpan.Zero);

        ApiResult result = await loader.ApproveAsync(ApproveHref, new ApproveTranslationRequest(proposalId, pageShowed));

        result.IsSuccess.ShouldBeTrue();
        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.ToString().ShouldBe(ApproveHref);
        handler.LastRequestBody.ShouldNotBeNull().ShouldContain(proposalId.ToString());
        handler.LastRequestBody.ShouldContain("2026-11-28T12:00:00.123");
    }

    [Fact]
    public async Task ApproveAsync_WhenForbidden_ReturnsFailureWithProblemDetails()
    {
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.Forbidden,
            """{ "title": "Brak uprawnień", "status": 403 }""",
            out _);

        ApiResult result = await loader.ApproveAsync(ApproveHref, new ApproveTranslationRequest(Guid.NewGuid(), DateTimeOffset.UnixEpoch));

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
    }

    private static TranslationDetailResponse DetailFixture() =>
        new(
            TranslationId.Create(TranslationGuid),
            FileId: 620756992,
            GossipId: 1002,
            SourceText: "You have <--DO_NOT_TOUCH!--> gold",
            ArgsOrder: "1",
            ArgsId: "1",
            TranslatedText: "Masz <--DO_NOT_TOUCH!--> złota",
            PreviousSourceText: "You had <--DO_NOT_TOUCH!--> gold",
            Submitter: new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
            Approver: null,
            Status: TranslationStatus.NeedsReview,
            CreatedAt: DateTimeOffset.UtcNow,
            UpdatedAt: DateTimeOffset.UtcNow);

    [Fact]
    public async Task LoadAsync_WhenTheTranslationsRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        // A missing rel means we do not call, never that we build a path (#610).
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        TranslationEditorLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Progress), CreateClient(handler));

        ApiResult<TranslationDetailResponse> result = await loader.LoadAsync(TranslationId.Create(TranslationGuid));

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task LoadAsync_WhenDiscoveryIsUnavailable_PassesThatProblemThrough()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        TranslationEditorLoader loader = new(StubDiscoveryCache.Unavailable(), CreateClient(handler));

        ApiResult<TranslationDetailResponse> result = await loader.LoadAsync(TranslationId.Create(TranslationGuid));

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(503);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task LoadRowsAfterAsync_AsksTheTranslationsRelForTheRowsAfterThePlaceInTheSameList()
    {
        // The list's own filters and page size, so the API names the page in the list the editor came from.
        TranslationEditorLoader loader = CreateLoader(
            HttpStatusCode.OK,
            """{ "items": [], "page": 4, "pageSize": 25, "totalCount": 99 }""",
            out StubHttpMessageHandler handler);
        TranslationListQuery list = TranslationListQuery.From(search: "axe", status: "Untranslated", page: 2, pageSize: 25);

        ApiResult<PaginationResponse<TranslationListItemResponse>> result = await loader.LoadRowsAfterAsync(list, "azoxOjI");

        result.IsSuccess.ShouldBeTrue();
        result.Value.Page.ShouldBe(4);
        handler.LastRequest.ShouldNotBeNull().Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri.ShouldNotBeNull().ToString().ShouldBe(
            $"{ResolvedTranslationsUri}?search=axe&status=Untranslated&after=azoxOjI&page=2&pageSize=25");
    }

    [Fact]
    public async Task LoadRowsAfterAsync_WhenTheTranslationsRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        // The editor then shows its "next row cannot be read" line instead of the error page (spec 0018).
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        TranslationEditorLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Progress), CreateClient(handler));

        ApiResult<PaginationResponse<TranslationListItemResponse>> result = await loader.LoadRowsAfterAsync(
            TranslationListQuery.From(search: null, status: null, page: 1), "azoxOjI");

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task LoadRowsAfterAsync_WhenDiscoveryIsUnavailable_PassesThatProblemThrough()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        TranslationEditorLoader loader = new(StubDiscoveryCache.Unavailable(), CreateClient(handler));

        ApiResult<PaginationResponse<TranslationListItemResponse>> result = await loader.LoadRowsAfterAsync(
            TranslationListQuery.From(search: null, status: null, page: 1), "azoxOjI");

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(503);
        handler.LastRequest.ShouldBeNull();
    }

    private static TranslationEditorLoader CreateLoader(
        HttpStatusCode statusCode,
        string jsonBody,
        out StubHttpMessageHandler handler)
    {
        handler = StubHttpMessageHandler.RespondWith(statusCode, jsonBody);
        return new TranslationEditorLoader(
            StubDiscoveryCache.AdvertisingGet(Rels.Translations),
            CreateClient(handler));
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
