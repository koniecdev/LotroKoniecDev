using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Frontend.Components.Pages.Glossary;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Glossary;

public sealed class GlossaryLoaderTests
{
    private const string BaseUrl = "https://localhost:5002/";

    /// <summary>The hrefs the API sends. The loader never builds one (#610).</summary>
    private const string AdvertisedHref = "/advertised/glossary-write";

    private const string AdvertisedHistoryHref = "/advertised/glossary-history";

    private static readonly Guid EntryId = Guid.Parse("0192a000-0000-7000-8000-0000000000aa");
    private static readonly string ResolvedGlossaryUri = BaseUrl.TrimEnd('/') + StubDiscoveryCache.HrefFor(Rels.Glossary);

    // The same JSON options as HttpClientApiExtensions.
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task ListAsync_GetsTheAdvertisedHrefWithTheSearchAndThePage()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, EmptyList());
        GlossaryLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Glossary), CreateClient(handler));

        ApiResult<PaginationResponse<GlossaryEntryResponse>> result =
            await loader.ListAsync(new ListGlossaryEntriesRequest("Stout-axe & co", Page: 3));

        result.IsSuccess.ShouldBeTrue();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.AbsoluteUri
            .ShouldBe($"{ResolvedGlossaryUri}?search=Stout-axe%20%26%20co&page=3&pageSize=100");
    }

    [Fact]
    public async Task ListAsync_WhenTheGlossaryRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, EmptyList());
        GlossaryLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Translations), CreateClient(handler));

        ApiResult<PaginationResponse<GlossaryEntryResponse>> result = await loader.ListAsync(new ListGlossaryEntriesRequest());

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task ListChangesAsync_FollowsTheHistoryLinkOfTheListWithTheEntryAndThePage()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK, EmptyList(new LinkDto(AdvertisedHistoryHref, Rels.History, "GET")));
        GlossaryLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Glossary), CreateClient(handler));

        await loader.ListChangesAsync(new ListGlossaryChangesRequest(EntryId, Page: 2));

        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.AbsoluteUri
            .ShouldBe($"{BaseUrl.TrimEnd('/')}{AdvertisedHistoryHref}?entryId={EntryId}&page=2&pageSize=50");
    }

    [Fact]
    public async Task ListChangesAsync_WhenTheListOffersNoHistory_FailsInPolishAndReadsNoHistory()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, EmptyList());
        GlossaryLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Glossary), CreateClient(handler));

        ApiResult<PaginationResponse<GlossaryChangeResponse>> result =
            await loader.ListChangesAsync(new ListGlossaryChangesRequest());

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        result.ProblemDetails.Title.ShouldBe("Historia glosariusza jest niedostępna.");
        handler.LastRequest!.RequestUri!.AbsoluteUri.ShouldStartWith(ResolvedGlossaryUri);
    }

    [Fact]
    public async Task ListChangesAsync_WhenTheListFails_PassesItsProblemOn()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.ServiceUnavailable, """{ "status": 503 }""");
        GlossaryLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Glossary), CreateClient(handler));

        ApiResult<PaginationResponse<GlossaryChangeResponse>> result =
            await loader.ListChangesAsync(new ListGlossaryChangesRequest());

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(503);
    }

    [Fact]
    public async Task CreateAsync_PostsTheTermToTheGivenHref()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.Created, "{}");
        GlossaryLoader loader = new(Substitute.For<IDiscoveryCache>(), CreateClient(handler));

        await loader.CreateAsync(AdvertisedHref, new CreateGlossaryEntryRequest("Shirriff", "Szeryf", "note", ["Szeryfka"], false));

        handler.LastRequest!.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.AbsolutePath.ShouldBe(AdvertisedHref);
        CreateGlossaryEntryRequest sent =
            JsonSerializer.Deserialize<CreateGlossaryEntryRequest>(handler.LastRequestBody!, ApiJsonOptions)!;
        (sent.EnglishTerm, sent.PolishTerm, sent.Note, sent.WarnsWhenMissing).ShouldBe(("Shirriff", "Szeryf", "note", false));
        sent.OtherPolishForms.ShouldBe(["Szeryfka"]);
    }

    [Fact]
    public async Task UpdateAsync_PutsTheTermWithTheVersionTheFormSaw()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        GlossaryLoader loader = new(Substitute.For<IDiscoveryCache>(), CreateClient(handler));

        await loader.UpdateAsync(
            AdvertisedHref, new UpdateGlossaryEntryRequest("Shirriff", "Szeryf", null, [], true, EntryId));

        handler.LastRequest!.Method.ShouldBe(HttpMethod.Put);
        handler.LastRequest.RequestUri!.AbsolutePath.ShouldBe(AdvertisedHref);
        JsonSerializer.Deserialize<UpdateGlossaryEntryRequest>(handler.LastRequestBody!, ApiJsonOptions)!
            .LatestChangeId.ShouldBe(EntryId);
    }

    [Fact]
    public async Task RemoveAsync_SendsADeleteToTheGivenHref()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.NoContent, string.Empty);
        GlossaryLoader loader = new(Substitute.For<IDiscoveryCache>(), CreateClient(handler));

        ApiResult result = await loader.RemoveAsync(AdvertisedHref);

        result.IsSuccess.ShouldBeTrue();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Delete);
        handler.LastRequest.RequestUri!.AbsolutePath.ShouldBe(AdvertisedHref);
    }

    [Fact]
    public async Task ImportAsync_PostsTheTermsAndReadsTheCounts()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK, """{ "added": 2, "alreadyPresent": 1 }""");
        GlossaryLoader loader = new(Substitute.For<IDiscoveryCache>(), CreateClient(handler));

        ApiResult<ImportGlossaryEntriesResponse> result = await loader.ImportAsync(
            AdvertisedHref, new ImportGlossaryEntriesRequest([new CreateGlossaryEntryRequest("Shirriff", "Szeryf")]));

        result.Value.ShouldBe(new ImportGlossaryEntriesResponse(2, 1));
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.AbsolutePath.ShouldBe(AdvertisedHref);
    }

    private static string EmptyList(params LinkDto[] links) =>
        JsonSerializer.Serialize(
            new PaginationResponse<GlossaryEntryResponse> { Items = [], Page = 1, PageSize = 1, TotalCount = 0, Links = links },
            ApiJsonOptions);

    private static TranslationSystemClient CreateClient(StubHttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(BaseUrl) });
}
