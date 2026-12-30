using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Frontend.Components.Pages.ImportExport;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Import;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.ImportExport;

public sealed class ImportExportLoaderTests
{
    private const string BaseUrl = "https://localhost:5002/";

    /// <summary>
    /// Looks nothing like the real route, so a passing assertion proves the loader followed the link (#610).
    /// </summary>
    private const string AdvertisedImportHref = "/advertised/import-into/42";

    private static readonly Guid GameVersionGuid = Guid.Parse("0192a000-0000-7000-8000-000000000099");
    private static readonly string ResolvedGameVersionsUri =
        BaseUrl.TrimEnd('/') + StubDiscoveryCache.HrefFor(Rels.GameVersions);

    // The same JSON options as HttpClientApiExtensions.
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task ListGameVersionsAsync_WhenTheGameVersionsRelIsAdvertised_GetsThatHref()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(
                new CollectionResponse<GameVersionResponse> { Items = [VersionFixture()] }, ApiJsonOptions),
            out StubHttpMessageHandler handler);

        await loader.ListGameVersionsAsync();

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.ToString().ShouldBe(ResolvedGameVersionsUri);
    }

    [Fact]
    public async Task ListGameVersionsAsync_WhenApiReturnsVersions_DeserializesEachOne()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(
                new CollectionResponse<GameVersionResponse> { Items = [VersionFixture()] }, ApiJsonOptions),
            out _);

        ApiResult<CollectionResponse<GameVersionResponse>> result = await loader.ListGameVersionsAsync();

        result.IsSuccess.ShouldBeTrue();
        GameVersionResponse version = result.Value.Items.ShouldHaveSingleItem();
        version.Id.Value.ShouldBe(GameVersionGuid);
        version.Version.ShouldBe("48.0");
        version.Status.ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task ListGameVersionsAsync_PreservesTheCollectionLinksSoTheRegisterRelCanGateImport()
    {
        // The page shows the import panel only when the `register` rel survives (#158).
        CollectionResponse<GameVersionResponse> collection = new()
        {
            Items = [VersionFixture()],
            Links = [new LinkDto("https://tms.example/api/v1/game-versions", Rels.Register, "POST")]
        };
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(collection, ApiJsonOptions),
            out _);

        ApiResult<CollectionResponse<GameVersionResponse>> result = await loader.ListGameVersionsAsync();

        result.IsSuccess.ShouldBeTrue();
        result.Value.Links.ShouldContain(link => link.Rel == Rels.Register);
    }

    [Fact]
    public async Task ListGameVersionsAsync_WhenApiFails_ReturnsFailureWithProblemDetails()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.InternalServerError,
            """{ "title": "Nie udało się wczytać wersji.", "status": 500 }""",
            out _);

        ApiResult<CollectionResponse<GameVersionResponse>> result = await loader.ListGameVersionsAsync();

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(500);
    }

    [Fact]
    public async Task ListGameVersionsAsync_WhenTheGameVersionsRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        // `game-versions` needs the translator role but /import-export only a login, so a signed-in
        // non-translator gets here (#610).
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        ImportExportLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Progress), CreateClient(handler));

        ApiResult<CollectionResponse<GameVersionResponse>> result = await loader.ListGameVersionsAsync();

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task ListGameVersionsAsync_WhenDiscoveryIsUnavailable_PassesThatProblemThrough()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        ImportExportLoader loader = new(StubDiscoveryCache.Unavailable(), CreateClient(handler));

        ApiResult<CollectionResponse<GameVersionResponse>> result = await loader.ListGameVersionsAsync();

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(503);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task DownloadTranslationFileAsync_WhenTheTranslationFileRelIsNotAdvertised_FailsWithoutCallingTheApi()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "body");
        ImportExportLoader loader = new(StubDiscoveryCache.AdvertisingGet(Rels.Progress), CreateClient(handler));

        ApiResult<ApiBodyStream> result = await loader.DownloadTranslationFileAsync();

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task DownloadTranslationFileAsync_WhenDiscoveryIsUnavailable_PassesThatProblemThrough()
    {
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "body");
        ImportExportLoader loader = new(StubDiscoveryCache.Unavailable(), CreateClient(handler));

        ApiResult<ApiBodyStream> result = await loader.DownloadTranslationFileAsync();

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(503);
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task ImportAsync_WhenGivenTheVersionsImportHref_PostsMultipartToIt()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(SummaryFixture(), ApiJsonOptions),
            out StubHttpMessageHandler handler);
        using MemoryStream file = new(Encoding.UTF8.GetBytes("620756992||1001||Witaj||NULL||NULL||1"));

        await loader.ImportAsync(AdvertisedImportHref, file, "exported.txt", allowMassRemoval: false);

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.ToString()
            .ShouldBe($"{BaseUrl}{AdvertisedImportHref.TrimStart('/')}");
    }

    [Fact]
    public async Task ImportAsync_SendsTheUploadedFileAsMultipartFormData()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(SummaryFixture(), ApiJsonOptions),
            out StubHttpMessageHandler handler);
        using MemoryStream file = new(Encoding.UTF8.GetBytes("620756992||1001||Witaj||NULL||NULL||1"));

        await loader.ImportAsync(AdvertisedImportHref, file, "exported.txt", allowMassRemoval: false);

        handler.LastRequestBody.ShouldNotBeNull();
        handler.LastRequestBody!.ShouldContain("name=file");
        handler.LastRequestBody.ShouldContain("exported.txt");
        handler.LastRequestBody.ShouldContain("620756992||1001||Witaj");
        handler.LastRequestBody.ShouldContain("Content-Type: text/plain");
    }

    [Fact]
    public async Task ImportAsync_WhenMassRemovalAllowed_PassesTheOverrideFlagInTheQueryString()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(SummaryFixture(), ApiJsonOptions),
            out StubHttpMessageHandler handler);
        using MemoryStream file = new(Encoding.UTF8.GetBytes("x"));

        await loader.ImportAsync(AdvertisedImportHref, file, "exported.txt", allowMassRemoval: true);

        handler.LastRequest!.RequestUri!.Query.ShouldBe("?allowMassRemoval=true");
    }

    [Fact]
    public async Task ImportAsync_OnSuccess_DeserializesEveryCounterOfTheSummary()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(SummaryFixture(), ApiJsonOptions),
            out _);
        using MemoryStream file = new(Encoding.UTF8.GetBytes("x"));

        ApiResult<ImportSummary> result =
            await loader.ImportAsync(AdvertisedImportHref, file, "exported.txt", allowMassRemoval: false);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Added.ShouldBe(3);
        result.Value.SourceChanged.ShouldBe(2);
        result.Value.Invalidated.ShouldBe(1);
        result.Value.Removed.ShouldBe(4);
        result.Value.Unchanged.ShouldBe(10);
        result.Value.Echoed.ShouldBe(7);
        result.Value.Warnings.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ImportAsync_WhenApiRejectsMassRemoval_ReturnsFailureWithProblemDetails()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.UnprocessableEntity,
            """{ "title": "Zbyt wiele usunięć", "status": 422 }""",
            out _);
        using MemoryStream file = new(Encoding.UTF8.GetBytes("x"));

        ApiResult<ImportSummary> result =
            await loader.ImportAsync(AdvertisedImportHref, file, "exported.txt", allowMassRemoval: false);

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(422);
    }

    [Fact]
    public async Task ImportCatalogAsync_WhenGivenTheHref_PostsTheZipAndTheLabelToItAndReadsTheWholeSummary()
    {
        // Arrange
        CatalogImportSummary summary = new(
            "Update 50.4",
            [new CatalogKindImportSummary("Quest", Entries: 11, Slots: 25, MatchedSlots: 23, DanglingSlots: 2)],
            [new CatalogImportWarning("CatalogImport.TextInUnknownPlace", "English.", "quests.xml", 3, 1879048195, ["@note"])]);
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.OK, JsonSerializer.Serialize(summary, ApiJsonOptions), out StubHttpMessageHandler handler);
        using MemoryStream zip = new("zip bytes"u8.ToArray());

        // Act
        ApiResult<CatalogImportSummary> result =
            await loader.ImportCatalogAsync("/advertised/catalog-import", zip, "lore.zip", "Łotr 50.4");

        // Assert
        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.ToString().ShouldBe($"{BaseUrl.TrimEnd('/')}/advertised/catalog-import");
        handler.LastRequestBody.ShouldNotBeNull();
        handler.LastRequestBody.ShouldContain("name=datasetLabel\r\n\r\nŁotr 50.4\r\n");
        handler.LastRequestBody.ShouldContain("name=file; filename=lore.zip");
        handler.LastRequestBody.ShouldContain("zip bytes");

        result.IsSuccess.ShouldBeTrue();
        result.Value.DatasetLabel.ShouldBe("Update 50.4");
        result.Value.PerKind.ShouldBe(summary.PerKind);
        CatalogImportWarning warning = result.Value.Warnings.ShouldHaveSingleItem();
        (warning.Code, warning.Message, warning.File, warning.Count, warning.FirstDid)
            .ShouldBe(("CatalogImport.TextInUnknownPlace", "English.", "quests.xml", 3, 1879048195));
        warning.Details.ShouldBe(["@note"]);
    }

    [Fact]
    public async Task ImportCatalogAsync_WhenTheApiRefusesTheZip_ReturnsItsProblem()
    {
        // Arrange
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.UnprocessableEntity,
            """{ "title": "Data Conflict", "status": 422, "errorCode": "CatalogImport.NotAZip" }""",
            out _);
        using MemoryStream zip = new("no zip"u8.ToArray());

        // Act
        ApiResult<CatalogImportSummary> result =
            await loader.ImportCatalogAsync("/advertised/catalog-import", zip, "lore.zip", "Update 50.4");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(422);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ImportCatalogAsync_WithNoHref_ThrowsAndSendsNothing(string? importHref)
    {
        // Arrange
        ImportExportLoader loader = CreateLoader(HttpStatusCode.OK, "{}", out StubHttpMessageHandler handler);
        using MemoryStream zip = new("zip bytes"u8.ToArray());

        // Act
        ArgumentException exception = await Should.ThrowAsync<ArgumentException>(
            () => loader.ImportCatalogAsync(importHref!, zip, "lore.zip", "Update 50.4"));

        // Assert
        exception.ParamName.ShouldBe("importHref");
        handler.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task ImportCatalogAsync_WithNoFile_Throws()
    {
        // Arrange
        ImportExportLoader loader = CreateLoader(HttpStatusCode.OK, "{}", out _);

        // Act
        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            () => loader.ImportCatalogAsync("/advertised/catalog-import", null!, "lore.zip", "Update 50.4"));

        // Assert
        exception.ParamName.ShouldBe("fileStream");
    }

    [Fact]
    public async Task ImportCatalogAsync_WithNullAsTheLabel_Throws()
    {
        // Arrange
        ImportExportLoader loader = CreateLoader(HttpStatusCode.OK, "{}", out _);
        using MemoryStream zip = new("zip bytes"u8.ToArray());

        // Act
        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            () => loader.ImportCatalogAsync("/advertised/catalog-import", zip, "lore.zip", null!));

        // Assert
        exception.ParamName.ShouldBe("datasetLabel");
    }

    [Fact]
    public async Task DownloadTranslationFileAsync_WhenTheTranslationFileRelIsAdvertised_GetsThatHref()
    {
        ImportExportLoader loader = CreateLoader(HttpStatusCode.OK, "file body", out StubHttpMessageHandler handler);

        ApiResult<ApiBodyStream> result = await loader.DownloadTranslationFileAsync();
        await using Stream stream = result.Value.Content;

        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Get);
        handler.LastRequest.RequestUri!.ToString()
            .ShouldBe(BaseUrl.TrimEnd('/') + StubDiscoveryCache.HrefFor(Rels.TranslationFile));
    }

    [Fact]
    public async Task DownloadTranslationFileAsync_OnSuccess_ReturnsTheRawBodyVerbatim()
    {
        const string body = "# polish.txt\n620756992||1001||Witaj w Śródziemiu!||NULL||NULL||1";
        ImportExportLoader loader = CreateLoader(HttpStatusCode.OK, body, out _);

        ApiResult<ApiBodyStream> result = await loader.DownloadTranslationFileAsync();

        result.IsSuccess.ShouldBeTrue();
        await using Stream stream = result.Value.Content;
        (await new StreamReader(stream, Encoding.UTF8).ReadToEndAsync()).ShouldBe(body);
    }

    [Fact]
    public async Task DownloadTranslationFileAsync_WhenNoArtifactExists_ReturnsFailureWithProblemDetails()
    {
        ImportExportLoader loader = CreateLoader(
            HttpStatusCode.NotFound,
            """{ "title": "Brak pliku tłumaczenia", "status": 404 }""",
            out _);

        ApiResult<ApiBodyStream> result = await loader.DownloadTranslationFileAsync();

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(404);
    }

    private static GameVersionResponse VersionFixture() =>
        new(GameVersionId.Create(GameVersionGuid), "48.0", DateTimeOffset.UnixEpoch, GameVersionStatus.Unprocessed);

    private static ImportSummary SummaryFixture() =>
        new(Added: 3, SourceChanged: 2, Invalidated: 1, Removed: 4, Unchanged: 10, Echoed: 7, Warnings: ["1 wiersz przywrócony."]);

    private static ImportExportLoader CreateLoader(
        HttpStatusCode statusCode,
        string body,
        out StubHttpMessageHandler handler)
    {
        handler = StubHttpMessageHandler.RespondWith(statusCode, body);
        return new ImportExportLoader(
            StubDiscoveryCache.AdvertisingGet(Rels.GameVersions, Rels.TranslationFile),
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
