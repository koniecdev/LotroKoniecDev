using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Application.Parsers;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Import;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.CoreLoop;

/// <summary>
/// The M2 definition of done end to end, through the public endpoints only and with no database seeding:
/// the slices add up to the admin and translator loop, and the downloaded file parses with the patcher's
/// own parser. Per-endpoint cases live in the other suites.
/// </summary>
[Collection("TranslationApi")]
public sealed class CoreLoopTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string TranslationsRoute = "/api/v1/translations";
    private const string FileRoute = "/api/v1/translation-files/pl";
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;

    public CoreLoopTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\" CASCADE;");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task CoreLoop_RegisterImportEditApproveDownload_FlowsThroughEndpointsParsesWithPatcherAndCaches()
    {
        using HttpClient admin = AdminClient();
        using HttpClient translator = TranslatorClient();

        // Register a game version, then import the English baseline against it (admin).
        Guid versionId = await RegisterVersionAsync(admin, "48.0");
        ImportSummary import = await ImportAsync(admin, versionId, Line(1, "English one"), Line(2, "English two"));
        import.Added.ShouldBe(2);

        // The catalog now lists two untranslated rows (translator).
        PaginationResponse<TranslationListItemResponse>? list = await (await translator.GetAsync(TranslationsRoute))
            .Content.ReadFromJsonAsync<PaginationResponse<TranslationListItemResponse>>(JsonOptions);
        list.ShouldNotBeNull();
        list.TotalCount.ShouldBe(2);
        list.Items.ShouldAllBe(item => item.Status == TranslationStatus.Untranslated);

        // Translate row 1 (translator) -> Draft, then approve it (admin) -> published.
        TranslationDetailResponse edited = await UpsertAsync(translator, gossipId: 1, polish: "Polski jeden");
        edited.Status.ShouldBe(TranslationStatus.Draft);

        HttpResponseMessage approve = await ApproveAsync(admin, edited);
        approve.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Download without logging in. The rebuild runs in the background (PERF-04), so poll.
        (HttpResponseMessage download, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (candidate, content) => candidate.IsSuccessStatusCode && content.Contains($"{FileId}||1||Polski jeden||NULL||NULL||1"));
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        download.Headers.ETag.ShouldNotBeNull();
        EntityTagHeaderValue etag = download.Headers.ETag!;
        file.ShouldContain($"{FileId}||1||Polski jeden||NULL||NULL||1");
        file.ShouldNotContain($"{FileId}||2||");

        // The file round-trips through the patcher's own parser.
        string tempFile = Path.Combine(Path.GetTempPath(), $"polish_{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tempFile, file);
        try
        {
            IReadOnlyList<LotroKoniecDev.Domain.Models.Translation> parsed =
                new TranslationFileParser().ParseFile(tempFile).Value.Translations;

            LotroKoniecDev.Domain.Models.Translation only = parsed.ShouldHaveSingleItem();
            only.FileId.ShouldBe(FileId);
            ((long)only.GossipId).ShouldBe(1L);
            only.Content.ShouldBe("Polski jeden");
            only.IsApproved.ShouldBeTrue();
        }
        finally
        {
            File.Delete(tempFile);
        }

        // The download is cacheable: a conditional re-request with the held ETag is a 304.
        using HttpClient conditional = _factory.CreateClient();
        conditional.DefaultRequestHeaders.IfNoneMatch.Add(etag);
        (await conditional.GetAsync(FileRoute)).StatusCode.ShouldBe(HttpStatusCode.NotModified);
    }

    [Fact]
    public async Task CoreLoop_ASaveOnAnApprovedRow_KeepsTheApprovedTextInTheFileUntilTheChangeIsApproved()
    {
        // #1384: before proposals, this save made the row a draft and took it out of the game file.
        using HttpClient admin = AdminClient();
        using HttpClient translator = TranslatorClient();
        Guid versionId = await RegisterVersionAsync(admin, "48.0");
        await ImportAsync(admin, versionId, Line(1, "English one"));
        TranslationDetailResponse first = await UpsertAsync(translator, gossipId: 1, polish: "Polski jeden");
        (await ApproveAsync(admin, first)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (HttpResponseMessage approvedDownload, _) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (candidate, content) => candidate.IsSuccessStatusCode && content.Contains($"{FileId}||1||Polski jeden||NULL||NULL||1"));
        EntityTagHeaderValue approvedEtag = approvedDownload.Headers.ETag.ShouldNotBeNull();

        // Act
        TranslationDetailResponse changed = await UpsertAsync(translator, gossipId: 1, polish: "Polski jeden, poprawiony");
        await _factory.Services.GetRequiredService<IPrecomputedTranslationFileProjector>().RebuildAsync("pl", CancellationToken.None);

        // Assert: the row stays approved, and even a fresh build of the file keeps the approved text.
        changed.Status.ShouldBe(TranslationStatus.Approved);
        changed.TranslatedText.ShouldBe("Polski jeden");
        using HttpClient conditional = _factory.CreateClient();
        conditional.DefaultRequestHeaders.IfNoneMatch.Add(approvedEtag);
        (await conditional.GetAsync(FileRoute)).StatusCode.ShouldBe(HttpStatusCode.NotModified);

        // Approving the change puts it in the file.
        (await ApproveAsync(admin, changed)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (_, string changedFile) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (candidate, content) => candidate.IsSuccessStatusCode
                && content.Contains($"{FileId}||1||Polski jeden, poprawiony||NULL||NULL||1"));
        changedFile.ShouldContain($"{FileId}||1||Polski jeden, poprawiony||NULL||NULL||1");
    }

    [Fact]
    public async Task UpdateCycle_SecondImportRewordsApprovedRow_InvalidatesAndDropsItFromDownload()
    {
        using HttpClient admin = AdminClient();
        using HttpClient translator = TranslatorClient();

        // Baseline: import, then translate and approve row 1.
        Guid firstVersion = await RegisterVersionAsync(admin, "48.0");
        await ImportAsync(admin, firstVersion, Line(1, "English one"), Line(2, "English two"));
        TranslationDetailResponse edited = await UpsertAsync(translator, gossipId: 1, polish: "Polski jeden");
        await ApproveAsync(admin, edited);

        (HttpResponseMessage firstDownload, string firstFile) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (candidate, content) => candidate.IsSuccessStatusCode && content.Contains($"{FileId}||1||Polski jeden||NULL||NULL||1"));
        firstFile.ShouldContain($"{FileId}||1||Polski jeden||NULL||NULL||1");
        firstDownload.Headers.ETag.ShouldNotBeNull();
        EntityTagHeaderValue firstEtag = firstDownload.Headers.ETag!;

        // A game update rewords row 1's English.
        Guid secondVersion = await RegisterVersionAsync(admin, "48.1");
        ImportSummary update = await ImportAsync(admin, secondVersion, Line(1, "English one reworded"), Line(2, "English two"));
        update.SourceChanged.ShouldBe(1);
        update.Invalidated.ShouldBe(1);
        update.Unchanged.ShouldBe(1);

        // Row 1 is now NeedsReview with its old English kept.
        TranslationDetailResponse? row1 = await (await translator.GetAsync($"{TranslationsRoute}/{edited.Id.Value}"))
            .Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        row1.ShouldNotBeNull();
        row1.Status.ShouldBe(TranslationStatus.NeedsReview);
        row1.PreviousSourceText.ShouldBe("English one");

        // The invalidated row leaves the file once the rebuild converges.
        (HttpResponseMessage secondDownload, string secondFile) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (candidate, content) => candidate.IsSuccessStatusCode && !content.Contains($"{FileId}||1||"));
        secondDownload.Headers.ETag.ShouldNotBe(firstEtag);
        secondFile.ShouldNotContain($"{FileId}||1||");
    }

    [Fact]
    public async Task UpdateCycle_AnImportThatRewordsAnApprovedRow_AddsNoProposal()
    {
        // Arrange: the import changes only the English; proposals come from people (spec 0014).
        using HttpClient admin = AdminClient();
        using HttpClient translator = TranslatorClient();
        Guid firstVersion = await RegisterVersionAsync(admin, "48.0");
        await ImportAsync(admin, firstVersion, Line(1, "English one"));
        TranslationDetailResponse edited = await UpsertAsync(translator, gossipId: 1, polish: "Polski jeden");
        await ApproveAsync(admin, edited);
        Guid secondVersion = await RegisterVersionAsync(admin, "48.1");

        // Act
        await ImportAsync(admin, secondVersion, Line(1, "English one reworded"));

        // Assert
        TranslationDetailResponse row = (await (await translator.GetAsync($"{TranslationsRoute}/{edited.Id.Value}"))
            .Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;
        row.Status.ShouldBe(TranslationStatus.NeedsReview);
        row.WaitingProposal.ShouldBeNull();
        row.LiveProposal.ShouldNotBeNull().Id.ShouldBe(edited.WaitingProposal.ShouldNotBeNull().Id);
    }

    [Fact]
    public async Task CoreLoop_ContentCarryingNewlinesAndBackslashes_SurvivesImportApproveDownloadAndPatcherParse()
    {
        // ADR-0039 end to end (#596): real newlines from the editor, and a literal backslash before 'n'.
        const string multiLinePolish = "Polski jeden\nDruga linia";
        const string backslashPolish = @"Sciezka C:\notes";
        const string escapedMultiLinePolish = @"Polski jeden\nDruga linia";
        const string escapedBackslashPolish = @"Sciezka C:\\notes";

        using HttpClient admin = AdminClient();
        using HttpClient translator = TranslatorClient();

        // The English baseline arrives escaped from the patcher's exporter.
        Guid versionId = await RegisterVersionAsync(admin, "48.0");
        await ImportAsync(admin, versionId, Line(1, @"English one\nsecond line"), Line(2, "English two"));

        // The catalog holds the raw source.
        TranslationDetailResponse first = await UpsertAsync(translator, gossipId: 1, polish: multiLinePolish);
        first.SourceText.ShouldBe("English one\nsecond line");

        TranslationDetailResponse second = await UpsertAsync(translator, gossipId: 2, polish: backslashPolish);
        (await ApproveAsync(admin, first)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ApproveAsync(admin, second)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Each row is one line in the file.
        (_, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (candidate, content) => candidate.IsSuccessStatusCode
                && content.Contains($"{FileId}||2||{escapedBackslashPolish}||NULL||NULL||1"));
        file.ShouldContain($"{FileId}||1||{escapedMultiLinePolish}||NULL||NULL||1");
        file.ShouldContain($"{FileId}||2||{escapedBackslashPolish}||NULL||NULL||1");

        // The patcher recovers the raw text.
        string tempFile = Path.Combine(Path.GetTempPath(), $"polish_{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tempFile, file);
        try
        {
            IReadOnlyList<LotroKoniecDev.Domain.Models.Translation> parsed =
                new TranslationFileParser().ParseFile(tempFile).Value.Translations;

            parsed.Count.ShouldBe(2);
            parsed[0].Content.ShouldBe(multiLinePolish);
            parsed[1].Content.ShouldBe(backslashPolish);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    private static string ApproveRoute(Guid translationId) => $"{TranslationsRoute}/{translationId}/approve";

    /// <summary>Approves the waiting proposal the save answered with, as a reviewer's page does (spec 0014).</summary>
    private static Task<HttpResponseMessage> ApproveAsync(HttpClient admin, TranslationDetailResponse saved)
        => admin.PostAsJsonAsync(
            ApproveRoute(saved.Id.Value),
            new ApproveTranslationRequest(saved.WaitingProposal.ShouldNotBeNull().Id.Value, saved.UpdatedAt));

    private static string Line(int gossipId, string text) => $"{FileId}||{gossipId}||{text}||NULL||NULL||1";

    private async Task<Guid> RegisterVersionAsync(HttpClient admin, string version)
    {
        HttpResponseMessage response = await admin.PostAsJsonAsync("/api/v1/game-versions", new RegisterGameVersionRequest(version));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        GameVersionResponse? body = await response.Content.ReadFromJsonAsync<GameVersionResponse>(JsonOptions);
        body.ShouldNotBeNull();
        return body.Id.Value;
    }

    private async Task<ImportSummary> ImportAsync(HttpClient admin, Guid versionId, params string[] lines)
    {
        ByteArrayContent fileContent = new(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using MultipartFormDataContent form = new() { { fileContent, "file", "exported.txt" } };

        HttpResponseMessage response = await admin.PostAsync($"/api/v1/game-versions/{versionId}/import", form);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>(JsonOptions);
        summary.ShouldNotBeNull();
        return summary;
    }

    private async Task<TranslationDetailResponse> UpsertAsync(HttpClient translator, int gossipId, string polish)
    {
        HttpResponseMessage response = await translator.PutAsJsonAsync(
            TranslationsRoute, new UpsertTranslationRequest(FileId, gossipId, polish));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        body.ShouldNotBeNull();
        return body;
    }

    private HttpClient AdminClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin));
        return client;
    }

    private HttpClient TranslatorClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator));
        return client;
    }
}
