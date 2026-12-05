using System.Net;
using System.Net.Http.Headers;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Import;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.E2E.Tests.Clients;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Shouldly;
using Xunit.Abstractions;

namespace LotroKoniecDev.TranslationSystem.E2E.Tests.Tests;

/// <summary>
/// The whole M2 core loop against the tms-api container, with a real admin token from auth-api (admin
/// also passes the translator policy).
/// </summary>
public sealed class CoreLoopE2ETests : E2ETestBase
{
    private const int FileId = 620_756_992;
    private const string Language = "pl";

    private readonly ITestOutputHelper _output;

    public CoreLoopE2ETests(E2ETestFixture fixture, ITestOutputHelper output) : base(fixture)
    {
        _output = output;
    }

    [Fact]
    public async Task CoreLoop_RegisterImportEditApproveDownload_FlowsThroughEndpointsAndCaches()
    {
        try
        {
            string adminToken = await LoginAsAdminAsync();
            TranslationSystemApiClient admin = CreateTmsClient(adminToken);
            TranslationSystemApiClient anonymous = CreateTmsClient();

            // Register a game version, then import the English baseline against it.
            GameVersionResponse version = await admin.RegisterGameVersionAsync("48.0");
            ImportSummary import = await admin.ImportAsync(version.Id.Value, Line(1, "English one"), Line(2, "English two"));
            import.Added.ShouldBe(2);

            // The catalog now lists two untranslated rows.
            PaginationResponse<TranslationListItemResponse> list = await admin.ListTranslationsAsync();
            list.TotalCount.ShouldBe(2);
            list.Items.ShouldAllBe(item => item.Status == TranslationStatus.Untranslated);

            // Translate row 1, which provisions the translator, then approve it.
            TranslationId rowOne = list.Items.Single(item => item.GossipId == 1).Id;
            TranslationDetailResponse edited = await admin.SaveTranslatedTextAsync(rowOne, "Polski jeden");
            edited.Status.ShouldBe(TranslationStatus.Draft);
            edited.Submitter.ShouldNotBeNull();

            HttpResponseMessage approve = await admin.ApproveRawAsync(edited);
            approve.StatusCode.ShouldBe(HttpStatusCode.NoContent);

            // Download without logging in. The rebuild runs in the background (PERF-04), so poll.
            (HttpResponseMessage download, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
                anonymous,
                Language,
                (candidate, content) => candidate.IsSuccessStatusCode && content.Contains($"{FileId}||1||Polski jeden||NULL||NULL||1"));
            download.StatusCode.ShouldBe(HttpStatusCode.OK);
            download.Headers.ETag.ShouldNotBeNull();
            EntityTagHeaderValue etag = download.Headers.ETag!;

            file.ShouldContain($"{FileId}||1||Polski jeden||NULL||NULL||1");
            file.ShouldNotContain($"{FileId}||2||");

            // The download is cacheable: a conditional re-request with the held ETag is a 304.
            HttpResponseMessage conditional = await anonymous.DownloadFileRawAsync(Language, etag);
            conditional.StatusCode.ShouldBe(HttpStatusCode.NotModified);

            // A save on the approved row waits for approval; players keep the approved text (#1384, spec 0014).
            TranslationDetailResponse changed = await admin.SaveTranslatedTextAsync(edited.Id, "Polski jeden, poprawiony");
            changed.Status.ShouldBe(TranslationStatus.Approved);
            changed.TranslatedText.ShouldBe("Polski jeden");
            changed.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Polski jeden, poprawiony");
            HttpResponseMessage afterTheSave = await anonymous.DownloadFileRawAsync(Language, etag);
            afterTheSave.StatusCode.ShouldBe(HttpStatusCode.NotModified);

            // Approving the change puts it in the game.
            HttpResponseMessage approveChange = await admin.ApproveRawAsync(changed);
            approveChange.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (_, string changedFile) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
                anonymous,
                Language,
                (candidate, content) => candidate.IsSuccessStatusCode
                    && content.Contains($"{FileId}||1||Polski jeden, poprawiony||NULL||NULL||1"));
            changedFile.ShouldContain($"{FileId}||1||Polski jeden, poprawiony||NULL||NULL||1");
        }
        catch (Exception)
        {
            _output.WriteLine(await Fixture.GetAuthApiLogsAsync());
            _output.WriteLine(await Fixture.GetTmsApiLogsAsync());
            throw;
        }
    }

    private static string Line(int gossipId, string text) => $"{FileId}||{gossipId}||{text}||NULL||NULL||1";
}
