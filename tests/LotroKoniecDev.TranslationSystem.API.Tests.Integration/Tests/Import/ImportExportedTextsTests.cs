using System.Data.Common;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.Import;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.Bulk;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Import;

[Collection("TranslationApi")]
public sealed class ImportExportedTextsTests : IAsyncLifetime
{
    private const int FileId = 620756992;

    private readonly TranslationSystemApiFactory _factory;

    public ImportExportedTextsTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\", "
            + "translation.\"TranslationArtifacts\" CASCADE;");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Import_AsAdminOnBaseline_ShouldReturn200AndCreateUntranslatedRows()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(Line(1, "Alpha"), Line(2, "Beta"), Line(3, "Gamma")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(3);
        summary.Unchanged.ShouldBe(0);
        (await CountTranslationsAsync()).ShouldBe(3);
        (await GetTranslationAsync(1))!.Status.ShouldBe(TranslationStatus.Untranslated);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Processed);
    }

    [Fact]
    public async Task Import_NewRowsWithNothingToTranslate_ShouldGetTheirOwnStatus()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act: row 4 is the game's line break, two typed characters, whose backslash the file escapes (ADR-0039).
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(Line(1, " "), Line(2, ""), Line(3, "...[ps]"), Line(4, @"\\n"), Line(5, "DNT - Blah!"), Line(6, "Alpha")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(6);
        (await GetTranslationAsync(1))!.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        (await GetTranslationAsync(2))!.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        (await GetTranslationAsync(3))!.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        (await GetTranslationAsync(4))!.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        (await GetTranslationAsync(5))!.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        (await GetTranslationAsync(6))!.Status.ShouldBe(TranslationStatus.Untranslated);
    }

    [Fact]
    public async Task Import_ChangedEnglishOfRowsWithNoPolish_ShouldJudgeThemAgainBothWays()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "TBD"), Line(3, "..")));
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(secondVersion), ExportContent(Line(1, "TBD"), Line(2, "Kill the wolves"), Line(3, "..")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.SourceChanged.ShouldBe(2);
        summary.Invalidated.ShouldBe(0);
        (await GetTranslationAsync(1))!.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        (await GetTranslationAsync(2))!.Status.ShouldBe(TranslationStatus.Untranslated);
        (await GetTranslationAsync(3))!.Status.ShouldBe(TranslationStatus.NothingToTranslate);
    }

    [Fact]
    public async Task Import_ChangedEnglishWithNothingToTranslateOnARowWithPolish_ShouldInvalidateAndKeepThePolish()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await AttachPolishAsync(gossipId: 1, polish: "Alfa");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "...")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Translation? row = await GetTranslationAsync(1);
        row!.Status.ShouldBe(TranslationStatus.NeedsReview);
        row.TranslatedText.ShouldBe("Alfa");
        row.PreviousSourceText.ShouldBe("Alpha");
    }

    [Fact]
    public async Task Import_IdenticalReUpload_ShouldBeIdempotent()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(versionId), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        DateTimeOffset firstSeenAt = (await GetTranslationAsync(1))!.UpdatedAt;

        // Act: re-upload the identical file to the same (now processed) version.
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(0);
        summary.Unchanged.ShouldBe(2);
        (await CountTranslationsAsync()).ShouldBe(2);
        // An unchanged row is left alone, so its timestamp must not move.
        (await GetTranslationAsync(1))!.UpdatedAt.ShouldBe(firstSeenAt);
    }

    [Fact]
    public async Task Import_SecondVersion_ShouldApplyAllDiffOutcomesAndInvalidatePolish()
    {
        // Arrange: baseline three rows, then attach Polish to row 1 so a source change invalidates it.
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta"), Line(3, "Gamma")));
        await AttachPolishAsync(gossipId: 1, polish: "Alfa");

        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act: row 1 reworded, row 2 unchanged, row 3 removed, row 4 added.
        HttpResponseMessage response = await client.PostAsync(
            $"{ImportRoute(secondVersion)}?allowMassRemoval=true",
            ExportContent(Line(1, "Alpha reworded"), Line(2, "Beta"), Line(4, "Delta")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(1);
        summary.SourceChanged.ShouldBe(1);
        summary.Invalidated.ShouldBe(1);
        summary.Removed.ShouldBe(1);
        summary.Unchanged.ShouldBe(1);

        Translation? invalidated = await GetTranslationAsync(1);
        invalidated!.Status.ShouldBe(TranslationStatus.NeedsReview);
        invalidated.PreviousSourceText.ShouldBe("Alpha");
        invalidated.Source.Text.ShouldBe("Alpha reworded");

        (await GetTranslationAsync(3))!.IsRemoved.ShouldBeTrue();
        (await GetTranslationAsync(4)).ShouldNotBeNull();
    }

    [Fact]
    public async Task Import_ReAddedRemovedRowWithIdenticalSource_ShouldRestoreApprovedStatusAndDistributeItAgain()
    {
        // Arrange: approve row 1, remove it in version two, re-add the identical English in version
        // three. The previous status comes back, Approved included (spec 0001).
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        await AttachPolishAsync(gossipId: 1, polish: "Alfa");
        await ApprovePolishAsync(gossipId: 1);

        GameVersionId secondVersion = await SeedVersionAsync("48.1");
        await client.PostAsync($"{ImportRoute(secondVersion)}?allowMassRemoval=true", ExportContent(Line(2, "Beta")));
        (await GetTranslationAsync(1))!.IsRemoved.ShouldBeTrue();

        // Wait until the row has left the artifact, so the final poll proves re-entry, not a stale file.
        await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            "/api/v1/translation-files/pl",
            (candidate, content) => candidate.IsSuccessStatusCode && !content.Contains($"{FileId}||1||"));

        GameVersionId thirdVersion = await SeedVersionAsync("48.2");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(thirdVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert: only the restore happens, reported as a warning, with status and Polish intact.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(0);
        summary.SourceChanged.ShouldBe(0);
        summary.Invalidated.ShouldBe(0);
        summary.Removed.ShouldBe(0);
        summary.Unchanged.ShouldBe(1);
        summary.Warnings.ShouldContain(warning => warning.Contains("1 previously-removed row"));

        Translation? restored = await GetTranslationAsync(1);
        restored!.IsRemoved.ShouldBeFalse();
        restored.Status.ShouldBe(TranslationStatus.Approved);
        restored.TranslatedText.ShouldBe("Alfa");

        // Back in the file once the debounced rebuild converges (PERF-04).
        (HttpResponseMessage download, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            "/api/v1/translation-files/pl",
            (candidate, content) => candidate.IsSuccessStatusCode && content.Contains($"{FileId}||1||Alfa||NULL||NULL||1"));
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        file.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
    }

    [Fact]
    public async Task Import_ReAddedRemovedRowWithChangedSource_ShouldClearRemovalAndInvalidate()
    {
        // Arrange: as above, but version three re-adds row 1 reworded (spec 0001).
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        await AttachPolishAsync(gossipId: 1, polish: "Alfa");
        await ApprovePolishAsync(gossipId: 1);

        GameVersionId secondVersion = await SeedVersionAsync("48.1");
        await client.PostAsync($"{ImportRoute(secondVersion)}?allowMassRemoval=true", ExportContent(Line(2, "Beta")));
        (await GetTranslationAsync(1))!.IsRemoved.ShouldBeTrue();

        GameVersionId thirdVersion = await SeedVersionAsync("48.2");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(thirdVersion), ExportContent(Line(1, "Alpha reworded"), Line(2, "Beta")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert: a source change, not a restore: removal cleared and the Polish invalidated.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(0);
        summary.SourceChanged.ShouldBe(1);
        summary.Invalidated.ShouldBe(1);
        summary.Removed.ShouldBe(0);
        summary.Unchanged.ShouldBe(1);
        summary.Warnings.ShouldNotContain(warning => warning.Contains("previously-removed"));

        Translation? reAdded = await GetTranslationAsync(1);
        reAdded!.IsRemoved.ShouldBeFalse();
        reAdded.Status.ShouldBe(TranslationStatus.NeedsReview);
        reAdded.PreviousSourceText.ShouldBe("Alpha");
        reAdded.Source.Text.ShouldBe("Alpha reworded");
        reAdded.TranslatedText.ShouldBe("Alfa");
    }

    [Fact]
    public async Task Import_SourceChangeRemovalAndRestoreOnRowsWithProposals_ShouldKeepThePointersAndWriteNoProposal()
    {
        // Arrange: the import loads whole rows, proposals included (ADR-0078), and changes none of them. Row 1
        // has a live text and gets reworded, row 2 has a waiting text and leaves the export, row 3 was removed
        // and comes back with the same English.
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(
            ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta"), Line(3, "Gamma"), Line(4, "Delta")));
        await AttachPolishAsync(gossipId: 1, polish: "Alfa");
        await ApprovePolishAsync(gossipId: 1);
        await AttachPolishAsync(gossipId: 2, polish: "Beta po polsku");
        await AttachPolishAsync(gossipId: 3, polish: "Gamma po polsku");

        GameVersionId secondVersion = await SeedVersionAsync("48.1");
        await client.PostAsync(
            $"{ImportRoute(secondVersion)}?allowMassRemoval=true",
            ExportContent(Line(1, "Alpha"), Line(2, "Beta"), Line(4, "Delta")));
        (await GetTranslationAsync(3))!.IsRemoved.ShouldBeTrue();
        TranslationProposalId? reworded = (await GetTranslationAsync(1))!.LiveProposalId;
        TranslationProposalId? leaving = (await GetTranslationAsync(2))!.WaitingProposalId;
        TranslationProposalId? comingBack = (await GetTranslationAsync(3))!.WaitingProposalId;

        GameVersionId thirdVersion = await SeedVersionAsync("48.2");
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            $"{ImportRoute(thirdVersion)}?allowMassRemoval=true",
            ExportContent(Line(1, "Alpha reworded"), Line(3, "Gamma"), Line(4, "Delta")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.SourceChanged.ShouldBe(1);
        summary.Removed.ShouldBe(1);
        summary.Warnings.ShouldContain(warning => warning.Contains("1 previously-removed row"));
        IReadOnlyList<string> commands = _factory.WriteContextSqlRecorder.Commands;
        commands.ShouldContain(command => command.Contains("UPDATE translation.\"Translations\""));
        commands.ShouldNotContain(command => command.Contains("UPDATE translation.\"TranslationProposals\""));
        commands.ShouldNotContain(command => command.Contains("INSERT INTO translation.\"TranslationProposals\""));
        reworded.ShouldNotBeNull();
        (await GetTranslationAsync(1))!.LiveProposalId.ShouldBe(reworded);
        leaving.ShouldNotBeNull();
        (await GetTranslationAsync(2))!.WaitingProposalId.ShouldBe(leaving);
        comingBack.ShouldNotBeNull();
        (await GetTranslationAsync(3))!.WaitingProposalId.ShouldBe(comingBack);
    }

    [Fact]
    public async Task Import_ExportFromPatchedDat_ShouldTreatEchoesAsUnchangedAndInvalidateOnlyTheRealEnglishChange()
    {
        // Arrange: the U49 shape (spec 0012): an export from the admin's own patched DAT. Rows 1-2
        // echo our Polish (row 2 with args, pinning the echo triple), row 3 was reverted to its
        // English, row 4's English really changed, row 5 is untranslated.
        const string placeholderPolish = "Witaj <--DO_NOT_TOUCH!--> przyjacielu";
        GameVersionId firstVersion = await SeedVersionAsync("48.8");
        using HttpClient client = AdminClient();
        static MultipartFormDataContent Baseline() =>
            ExportContent(
                Line(1, "Alpha"),
                LineWithArgs(2, "Greet <--DO_NOT_TOUCH!--> friend", "1-1"),
                Line(3, "Gamma"),
                Line(4, "Delta"),
                Line(5, "Epsilon"));
        await client.PostAsync(ImportRoute(firstVersion), Baseline());
        foreach ((int gossipId, string polish) in new[] { (1, "Alfa"), (2, placeholderPolish), (3, "Gama"), (4, "Delty") })
        {
            await AttachPolishAsync(gossipId, polish);
            await ApprovePolishAsync(gossipId);
        }

        // The approvals above went straight to the database, so a re-upload schedules the rebuild that
        // puts all four rows in the file. The final poll then proves row 4 leaving it.
        await client.PostAsync(ImportRoute(firstVersion), Baseline());
        await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            "/api/v1/translation-files/pl",
            (candidate, content) => candidate.IsSuccessStatusCode && content.Contains($"{FileId}||4||Delty||NULL||NULL||1"));

        DateTimeOffset residentUpdatedAt = (await GetTranslationAsync(1))!.UpdatedAt;
        GameVersionId secondVersion = await SeedVersionAsync("49.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(secondVersion),
            ExportContent(
                Line(1, "Alfa"),
                LineWithArgs(2, placeholderPolish, "1-1"),
                Line(3, "Gamma"),
                Line(4, "Delta reworded"),
                Line(5, "Epsilon")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert: only the real change is invalidated; the echoes are counted and left untouched.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(0);
        summary.SourceChanged.ShouldBe(1);
        summary.Invalidated.ShouldBe(1);
        summary.Removed.ShouldBe(0);
        summary.Unchanged.ShouldBe(4);
        summary.Echoed.ShouldBe(2);

        Translation? echoed = await GetTranslationAsync(1);
        echoed!.Source.Text.ShouldBe("Alpha");
        echoed.TranslatedText.ShouldBe("Alfa");
        echoed.Status.ShouldBe(TranslationStatus.Approved);
        echoed.PreviousSourceText.ShouldBeNull();
        echoed.LastSourceChangeInVersion.ShouldBeNull();
        echoed.UpdatedAt.ShouldBe(residentUpdatedAt);

        Translation? echoedWithArgs = await GetTranslationAsync(2);
        echoedWithArgs!.Source.Text.ShouldBe("Greet <--DO_NOT_TOUCH!--> friend");
        echoedWithArgs.Source.ArgsOrder.ShouldBe("1-1");
        echoedWithArgs.Source.ArgsId.ShouldBe("1-1");
        echoedWithArgs.TranslatedText.ShouldBe(placeholderPolish);
        echoedWithArgs.Status.ShouldBe(TranslationStatus.Approved);

        Translation? collateral = await GetTranslationAsync(3);
        collateral!.Source.Text.ShouldBe("Gamma");
        collateral.Status.ShouldBe(TranslationStatus.Approved);

        Translation? invalidated = await GetTranslationAsync(4);
        invalidated!.Status.ShouldBe(TranslationStatus.NeedsReview);
        invalidated.PreviousSourceText.ShouldBe("Delta");
        invalidated.Source.Text.ShouldBe("Delta reworded");
        invalidated.TranslatedText.ShouldBe("Delty");

        // The file keeps every echoed row and drops only the invalidated one (PERF-04).
        (HttpResponseMessage download, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            "/api/v1/translation-files/pl",
            (candidate, content) => candidate.IsSuccessStatusCode && !content.Contains($"{FileId}||4||"));
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        file.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        file.ShouldContain($"{FileId}||2||{placeholderPolish}||1-1||1-1||1");
        file.ShouldContain($"{FileId}||3||Gama||NULL||NULL||1");
        file.ShouldNotContain($"{FileId}||4||");
    }

    [Fact]
    public async Task Import_ExportWithAnOlderApprovedText_ShouldKeepTheRowInTheFileAndCountAnEcho()
    {
        // Arrange: the game still holds the first text of row 1, because the second one was approved after the
        // admin last patched it (#1901). Row 2 really changes: when it leaves the file, the rebuild after the
        // import has run.
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        await ApproveInTurnAsync(1, "Alfa stara", "Alfa");
        await ApproveInTurnAsync(2, "Beta po polsku");
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            "/api/v1/translation-files/pl",
            (candidate, content) => candidate.IsSuccessStatusCode && content.Contains($"{FileId}||2||Beta po polsku||NULL||NULL||1"));
        DateTimeOffset updatedAt = (await GetTranslationAsync(1))!.UpdatedAt;
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(secondVersion), ExportContent(Line(1, "Alfa stara"), Line(2, "Beta reworded")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.Unchanged.ShouldBe(1);
        summary.SourceChanged.ShouldBe(1);
        summary.Invalidated.ShouldBe(1);

        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Alpha");
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.TranslatedText.ShouldBe("Alfa");
        row.LastSourceChangeInVersion.ShouldBeNull();
        row.UpdatedAt.ShouldBe(updatedAt);

        (HttpResponseMessage download, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            "/api/v1/translation-files/pl",
            (candidate, content) => candidate.IsSuccessStatusCode && !content.Contains($"{FileId}||2||"));
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        file.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        file.ShouldNotContain($"{FileId}||2||");
    }

    [Theory]
    [InlineData("Alfa pierwsza")]
    [InlineData("Alfa druga")]
    public async Task Import_ExportWithAnyOfSeveralOlderApprovedTexts_ShouldCountAnEcho(string inTheGame)
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, "Alfa pierwsza", "Alfa druga", "Alfa");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, inTheGame)));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Alpha");
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.TranslatedText.ShouldBe("Alfa");
    }

    [Fact]
    public async Task Import_ExportWithAnOlderApprovedTextWithArguments_ShouldCountAnEcho()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(
            ImportRoute(firstVersion), ExportContent(LineWithArgs(1, "Greet <--DO_NOT_TOUCH!--> friend", "1-1")));
        await ApproveInTurnAsync(1, "Witaj <--DO_NOT_TOUCH!--> druhu", "Witaj <--DO_NOT_TOUCH!--> przyjacielu");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(secondVersion), ExportContent(LineWithArgs(1, "Witaj <--DO_NOT_TOUCH!--> druhu", "1-1")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Greet <--DO_NOT_TOUCH!--> friend");
        row.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public async Task Import_ExportWithAnOlderApprovedTextFullOfDelimiters_ShouldCountAnEcho()
    {
        // Arrange: the characters that an array or a joined text would have to escape.
        const string olderText = "Rzekł: \"Witaj, {druhu}\"\nC:\\ścieżka, NULL";
        const string olderTextInTheFile = "Rzekł: \"Witaj, {druhu}\"\\nC:\\\\ścieżka, NULL";
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, olderText, "Alfa");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(secondVersion), ExportContent(Line(1, olderTextInTheFile)));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Alpha");
        row.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public async Task Import_ExportWithAnOlderApprovedTextOfARowInNeedsReview_ShouldCountAnEchoAndKeepTheStatus()
    {
        // Arrange: the English changed and nobody approved the row again yet, so it is not in the players' file.
        // The import still knows its older texts, unlike the builder of that file, which reads only approved rows.
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, "Alfa stara", "Alfa");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");
        await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alpha reworded")));
        GameVersionId thirdVersion = await SeedVersionAsync("48.2");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(thirdVersion), ExportContent(Line(1, "Alfa stara")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Alpha reworded");
        row.Status.ShouldBe(TranslationStatus.NeedsReview);
        row.LastSourceChangeInVersion.ShouldBe(secondVersion);
    }

    [Fact]
    public async Task Import_RemovedRowThatComesBackWithAnOlderApprovedText_ShouldRestoreItAndCountAnEcho()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        await ApproveInTurnAsync(1, "Alfa stara", "Alfa");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");
        await client.PostAsync($"{ImportRoute(secondVersion)}?allowMassRemoval=true", ExportContent(Line(2, "Beta")));
        (await GetTranslationAsync(1))!.IsRemoved.ShouldBeTrue();
        GameVersionId thirdVersion = await SeedVersionAsync("48.2");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(thirdVersion), ExportContent(Line(1, "Alfa stara"), Line(2, "Beta")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        summary.Warnings.ShouldContain(warning => warning.Contains("1 previously-removed row"));
        Translation? row = await GetTranslationAsync(1);
        row!.IsRemoved.ShouldBeFalse();
        row.Source.Text.ShouldBe("Alpha");
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.TranslatedText.ShouldBe("Alfa");
    }

    [Fact]
    public async Task Import_ExportWithTheTextThatWasLiveBeforeARestore_ShouldCountAnEcho()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, "Alfa pierwsza", "Alfa druga");
        await RestoreOlderTextAsync(1, "Alfa pierwsza");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alfa druga")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Alpha");
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.TranslatedText.ShouldBe("Alfa pierwsza");
    }

    [Fact]
    public async Task Import_ExportWithATextApprovedBeforeTheLastEnglishChange_ShouldCountAnEchoAndKeepTheCurrentEnglish()
    {
        // Arrange: the second version is registered after the older text was approved, so a time limit like the
        // one of the players' file would leave that text out. The import has no such limit (ADR-0047).
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, "Alfa stara");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");
        await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alpha reworded")));
        await ApproveInTurnAsync(1, "Alfa nowa");
        GameVersionId thirdVersion = await SeedVersionAsync("48.2");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(thirdVersion), ExportContent(Line(1, "Alfa stara")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Alpha reworded");
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.LastSourceChangeInVersion.ShouldBe(secondVersion);
    }

    [Fact]
    public async Task Import_ExportWithATextApprovedAgainForANewEnglishAndReplacedLater_ShouldCountAnEcho()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, "Alfa");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");
        await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alpha reworded")));
        await ApproveLiveTextAgainAsync(1);
        await ApproveInTurnAsync(1, "Alfa nowa");
        GameVersionId thirdVersion = await SeedVersionAsync("48.2");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(thirdVersion), ExportContent(Line(1, "Alfa")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Alpha reworded");
        row.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public async Task Import_ExportWithAReplacedDraftThatWasNeverApproved_ShouldBeARealChange()
    {
        // Arrange: a draft never reaches the players' file, so no game can hold it.
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await AttachPolishAsync(gossipId: 1, polish: "Alfa robocza");
        await ApproveInTurnAsync(1, "Alfa");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alfa robocza")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(0);
        summary.SourceChanged.ShouldBe(1);
        (await GetTranslationAsync(1))!.Status.ShouldBe(TranslationStatus.NeedsReview);
    }

    [Fact]
    public async Task Import_ExportWithTheWaitingTextOfARowWithALiveText_ShouldBeARealChangeAndKeepItWaiting()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, "Alfa");
        await AttachPolishAsync(gossipId: 1, polish: "Alfa czekająca");
        TranslationProposalId? waiting = (await GetTranslationAsync(1))!.WaitingProposalId;
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alfa czekająca")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(0);
        summary.SourceChanged.ShouldBe(1);
        waiting.ShouldNotBeNull();
        (await GetTranslationAsync(1))!.WaitingProposalId.ShouldBe(waiting);
    }

    [Fact]
    public async Task Import_ExportWithAnOlderApprovedTextOfARowWithAWaitingText_ShouldCountAnEchoAndKeepItWaiting()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, "Alfa stara", "Alfa");
        await AttachPolishAsync(gossipId: 1, polish: "Alfa czekająca");
        TranslationProposalId? waiting = (await GetTranslationAsync(1))!.WaitingProposalId;
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alfa stara")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(1);
        summary.SourceChanged.ShouldBe(0);
        waiting.ShouldNotBeNull();
        Translation? row = await GetTranslationAsync(1);
        row!.Source.Text.ShouldBe("Alpha");
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.WaitingProposalId.ShouldBe(waiting);
    }

    [Fact]
    public async Task Import_RealEnglishChangeOfARowWithOlderTexts_ShouldInvalidateIt()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        await ApproveInTurnAsync(1, "Alfa stara", "Alfa");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alpha reworded")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(0);
        summary.Invalidated.ShouldBe(1);
        Translation? row = await GetTranslationAsync(1);
        row!.Status.ShouldBe(TranslationStatus.NeedsReview);
        row.Source.Text.ShouldBe("Alpha reworded");
        row.PreviousSourceText.ShouldBe("Alpha");
    }

    [Fact]
    public async Task Import_ExportWithAnOlderTextOfAnotherRow_ShouldBeARealChange()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        await ApproveInTurnAsync(1, "Alfa stara", "Alfa");
        await ApproveInTurnAsync(2, "Beta po polsku");
        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(secondVersion), ExportContent(Line(1, "Alpha"), Line(2, "Alfa stara")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Echoed.ShouldBe(0);
        summary.SourceChanged.ShouldBe(1);
        (await GetTranslationAsync(2))!.Source.Text.ShouldBe("Alfa stara");
    }

    [Fact]
    public async Task Import_MassRemovalWithoutOverride_ShouldReturn422AndLeaveStateIntact()
    {
        // Arrange: baseline three rows, then upload that drops two of them (67% > 20%).
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta"), Line(3, "Gamma")));

        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await GetTranslationAsync(2))!.IsRemoved.ShouldBeFalse();
        (await GetTranslationAsync(3))!.IsRemoved.ShouldBeFalse();
        // All or nothing: the version must not become processed.
        (await GetVersionStatusAsync(secondVersion)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_WithMassRemovalAllowedByTheSharedRequest_ShouldRemoveTheRows()
    {
        // Arrange: the same drop as above. The address comes from the record the website uses, so a
        // name the API stops binding fails here (#1478).
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta"), Line(3, "Gamma")));

        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(secondVersion, new ImportExportedTextsRequest(AllowMassRemoval: true)),
            ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetTranslationAsync(2))!.IsRemoved.ShouldBeTrue();
        (await GetTranslationAsync(3))!.IsRemoved.ShouldBeTrue();
        (await GetVersionStatusAsync(secondVersion)).ShouldBe(GameVersionStatus.Processed);
    }

    [Fact]
    public async Task Import_WithTheSharedRequestAtItsDefault_ShouldRefuseAMassRemoval()
    {
        // Arrange
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta"), Line(3, "Gamma")));

        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(secondVersion, new ImportExportedTextsRequest()),
            ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await GetTranslationAsync(2))!.IsRemoved.ShouldBeFalse();
        (await GetVersionStatusAsync(secondVersion)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_WhileOlderVersionUnprocessed_ShouldSupersedeItInTheSameTransaction()
    {
        // Arrange: the admin skips the older version (spec 0001).
        GameVersionId olderVersion = await SeedVersionAsync("48.0", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        GameVersionId newerVersion = await SeedVersionAsync("48.1", new DateTimeOffset(2026, 6, 8, 0, 0, 0, TimeSpan.Zero));
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(newerVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        (await GetVersionStatusAsync(newerVersion)).ShouldBe(GameVersionStatus.Processed);
        (await GetVersionStatusAsync(olderVersion)).ShouldBe(GameVersionStatus.Superseded);
        summary.Warnings.ShouldContain(warning => warning.Contains("1 older unprocessed version"));
    }

    [Fact]
    public async Task Import_AgainstASupersededVersion_ShouldReturn422AndPersistNothing()
    {
        // Arrange: the upload matches the catalog exactly, so the supersede check, not the mass-removal
        // guard, rejects it.
        GameVersionId olderVersion = await SeedVersionAsync("48.0", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        GameVersionId newerVersion = await SeedVersionAsync("48.1", new DateTimeOffset(2026, 6, 8, 0, 0, 0, TimeSpan.Zero));
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(newerVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(olderVersion), ExportContent(Line(1, "Alpha"), Line(2, "Beta")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("GameVersionEntity.SupersededCannotBeProcessed");
        (await GetVersionStatusAsync(olderVersion)).ShouldBe(GameVersionStatus.Superseded);
        (await GetVersionStatusAsync(newerVersion)).ShouldBe(GameVersionStatus.Processed);
        (await CountTranslationsAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task Import_WhileANewerVersionIsUnprocessed_ShouldLeaveTheNewerVersionUnprocessed()
    {
        // Arrange: three stacked versions; the admin uploads only the middle one.
        GameVersionId olderVersion = await SeedVersionAsync("48.0", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        GameVersionId targetVersion = await SeedVersionAsync("48.1", new DateTimeOffset(2026, 6, 8, 0, 0, 0, TimeSpan.Zero));
        GameVersionId newerVersion = await SeedVersionAsync("48.2", new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero));
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(targetVersion), ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetVersionStatusAsync(targetVersion)).ShouldBe(GameVersionStatus.Processed);
        (await GetVersionStatusAsync(olderVersion)).ShouldBe(GameVersionStatus.Superseded);
        (await GetVersionStatusAsync(newerVersion)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_WhenTheDatesDisagreeWithTheNumbers_ShouldSupersedeOnlyTheLowerNumber()
    {
        // Arrange: 48.10 is higher than 48.9, although it was registered first and is lower as text.
        using HttpClient admin = AdminClient();
        GameVersionId higherVersion = await SeedVersionAsync("48.11", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        GameVersionId targetVersion = await SeedVersionAsync("48.10", new DateTimeOffset(2026, 6, 8, 0, 0, 0, TimeSpan.Zero));
        GameVersionId lowerVersion = await SeedVersionAsync("48.9", new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero));

        // Act
        HttpResponseMessage response = await admin.PostAsync(ImportRoute(targetVersion), ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetVersionStatusAsync(targetVersion)).ShouldBe(GameVersionStatus.Processed);
        (await GetVersionStatusAsync(lowerVersion)).ShouldBe(GameVersionStatus.Superseded);
        (await GetVersionStatusAsync(higherVersion)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_WhenALowerVersionIsAlreadySuperseded_ShouldNotCountItAsSkippedAgain()
    {
        // Arrange: the import into 48.1 skipped 48.0.
        GameVersionId skippedVersion = await SeedVersionAsync("48.0");
        GameVersionId firstVersion = await SeedVersionAsync("48.1");
        GameVersionId secondVersion = await SeedVersionAsync("48.2");
        using HttpClient client = AdminClient();
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(Line(1, "Alpha")));
        (await GetVersionStatusAsync(skippedVersion)).ShouldBe(GameVersionStatus.Superseded);

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(secondVersion), ExportContent(Line(1, "Alpha")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Warnings.ShouldNotContain(warning => warning.Contains("older unprocessed version"));
        (await GetVersionStatusAsync(skippedVersion)).ShouldBe(GameVersionStatus.Superseded);
        (await GetVersionStatusAsync(secondVersion)).ShouldBe(GameVersionStatus.Processed);
    }

    [Fact]
    public async Task Import_TruncatedFile_ShouldReturn422()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        string truncated = string.Join('\n', Line(1, "Alpha"), "620756992||2||missing trailing fields");

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), TextContent(truncated));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await CountTranslationsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Import_WithUtf8BomAndAnInvalidByte_ShouldReturn422AndPersistNothing()
    {
        // Arrange: a six-column row, because no digest check would refuse its damaged text.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        byte[] export =
        [
            0xEF, 0xBB, 0xBF,
            .. Encoding.UTF8.GetBytes($"{Line(1, "Alpha")}\n{FileId}||2||Be"),
            0xFF,
            .. Encoding.UTF8.GetBytes("ta||NULL||NULL||1"),
        ];

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), TextContent(export));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("Import.ParseFailed");
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("at least 1 unparseable line(s)");
        body.ShouldContain("line 2: The upload is not valid UTF-8");
        (await CountTranslationsAsync()).ShouldBe(0);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_AsTranslator_ShouldReturn403()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator));

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Import_ForUnknownVersion_ShouldReturn404()
    {
        // Arrange
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(GameVersionId.Create()),
            ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Import_WithoutToken_ShouldReturn401()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = _factory.CreateClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment, no rows")]
    public async Task Import_EmptyOrCommentsOnlyFile_ShouldReturn422EmptyUpload(string fileContent)
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), TextContent(fileContent));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("Import.EmptyUpload");
        (await CountTranslationsAsync()).ShouldBe(0);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_DuplicateFragmentKeyInUpload_ShouldReturn422()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId), ExportContent(Line(1, "Alpha"), Line(1, "Alpha duplicate")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("Import.DuplicateFragmentKey");
        (await CountTranslationsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Import_DuplicateFragmentKeysFarApart_ShouldReturn422ThroughTheStreamingPath()
    {
        // Arrange: the duplicate sits thousands of lines later, so only the key map can catch it.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        StringBuilder builder = new();
        builder.Append(Line(1, "Alpha")).Append('\n');
        for (int gossipId = 2; gossipId <= 3_000; gossipId++)
        {
            builder.Append(Line(gossipId, $"Text {gossipId}")).Append('\n');
        }

        builder.Append(Line(1, "Alpha duplicate"));

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), TextContent(builder.ToString()));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("Import.DuplicateFragmentKey");
        (await CountTranslationsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Import_ChangesSpanningMultipleApplyChunks_ShouldApplyEveryChunk()
    {
        // Arrange: chunk size 2 puts 5 reworded rows into 3 chunks and 3 removals into 2 (spec 0006).
        using WebApplicationFactory<Program> factory = WithApplyChunkSize(2);
        GameVersionId firstVersion = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient(factory);
        await client.PostAsync(ImportRoute(firstVersion), ExportContent(
            Line(1, "A"), Line(2, "B"), Line(3, "C"), Line(4, "D"), Line(5, "E"),
            Line(6, "F"), Line(7, "G"), Line(8, "H")));

        GameVersionId secondVersion = await SeedVersionAsync("48.1");

        // Act: rows 1-5 reworded, rows 6-8 removed (37% needs the override).
        HttpResponseMessage response = await client.PostAsync(
            $"{ImportRoute(secondVersion)}?allowMassRemoval=true",
            ExportContent(Line(1, "A2"), Line(2, "B2"), Line(3, "C2"), Line(4, "D2"), Line(5, "E2")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert: the version is still processed after the chunked saves cleared the tracker.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.SourceChanged.ShouldBe(5);
        summary.Removed.ShouldBe(3);
        summary.Unchanged.ShouldBe(0);
        (await GetTranslationAsync(1))!.Source.Text.ShouldBe("A2");
        (await GetTranslationAsync(3))!.Source.Text.ShouldBe("C2");
        (await GetTranslationAsync(5))!.Source.Text.ShouldBe("E2");
        (await GetTranslationAsync(6))!.IsRemoved.ShouldBeTrue();
        (await GetTranslationAsync(8))!.IsRemoved.ShouldBeTrue();
        (await GetVersionStatusAsync(secondVersion)).ShouldBe(GameVersionStatus.Processed);
    }

    [Fact]
    public async Task Import_WithOctetStreamFilePart_ShouldStillSucceed()
    {
        // Arrange: the parser is the only gate, not the declared MIME type.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        ByteArrayContent fileContent = new(Encoding.UTF8.GetBytes(Line(1, "Alpha")));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using MultipartFormDataContent body = new() { { fileContent, "file", "exported.bin" } };

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), body);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CountTranslationsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Import_BodyExceedingConfiguredUploadLimit_ShouldReturn413()
    {
        // Arrange: a tiny ceiling (#208). Import:MaxUploadBytes drives both the body cap and the
        // multipart cap, and both map to 413, so this does not care which one fires.
        const long uploadLimit = 64 * 1024;
        using WebApplicationFactory<Program> factory = WithUploadLimit(uploadLimit);
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient(factory);

        string oversized = string.Join('\n', Enumerable.Repeat(Line(1, "Alpha"), 5_000));
        Encoding.UTF8.GetByteCount(oversized).ShouldBeGreaterThan((int)uploadLimit);

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), TextContent(oversized));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await CountTranslationsAsync()).ShouldBe(0);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_BodyWithinConfiguredUploadLimit_ShouldStillSucceed()
    {
        // Arrange: the same tiny ceiling, with a payload under it.
        const long uploadLimit = 64 * 1024;
        using WebApplicationFactory<Program> factory = WithUploadLimit(uploadLimit);
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient(factory);

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), ExportContent(Line(1, "Alpha")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CountTranslationsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Import_Baseline_ShouldBulkInsertEveryRowWithoutEfInserts()
    {
        // Arrange: every row new. 5,000 rows keep the upload above ASP.NET's 64 KB form buffer, so both
        // passes re-read a file spooled to disk. The control row proves that the INSERT text asserted
        // below still matches an EF insert.
        const int rowCount = 5_000;
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        using MultipartFormDataContent body = LargeExportContent(rowCount);
        body.Headers.ContentLength.ShouldNotBeNull().ShouldBeGreaterThan(64L * 1024);
        _factory.WriteContextSqlRecorder.Clear();
        await InsertAndDeleteControlRowAsync(versionId);

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), body);
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(rowCount);
        (await CountTranslationsAsync()).ShouldBe(rowCount);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Processed);

        // The COPY goes around EF (ADR-0011), so the one INSERT is the control row. The UPDATE proves the
        // recorder saw this request.
        IReadOnlyList<string> commands = _factory.WriteContextSqlRecorder.Commands;
        commands.ShouldContain(command => command.Contains("UPDATE translation.\"GameVersions\""));
        commands.Count(command => command.Contains("INSERT INTO translation.\"Translations\""))
            .ShouldBe(1, "0: the text no longer matches an EF insert; more: the import wrote rows through EF");
    }

    [Fact]
    public async Task Import_BulkCopyThenFailureBeforeCommit_ShouldRollBackTheCopiedRows()
    {
        // Arrange: pins that the COPY joins the transaction (ADR-0011): copy, then throw before the
        // commit.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using IServiceScope scope = _factory.Services.CreateScope();
        IBulkTranslationInserter inserter = scope.ServiceProvider.GetRequiredService<IBulkTranslationInserter>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        List<Translation> rows = [NewUntranslated(10, "Ten", versionId), NewUntranslated(11, "Eleven", versionId)];
        InvalidOperationException induced = new("induced mid-transaction failure");

        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(() =>
            unitOfWork.ExecuteInTransactionAsync(async transactionToken =>
            {
                await inserter.InsertAsync(AsStream(rows), transactionToken);
                throw induced;
            }));

        // Assert
        thrown.ShouldBeSameAs(induced);
        (await CountTranslationsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Import_BaselineRowWithArguments_ShouldCopyArgsColumnsVerbatim()
    {
        // Arrange: every other baseline uses NULL args, so this pins the COPY writer's non-null path.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();
        string rowWithArgs = $"{FileId}||7||Greet <--DO_NOT_TOUCH!--> friend||2-1||1-1||1";

        // Act
        HttpResponseMessage response = await client.PostAsync(ImportRoute(versionId), TextContent(rowWithArgs));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Translation? copied = await GetTranslationAsync(7);
        copied.ShouldNotBeNull();
        copied.Source.Text.ShouldBe("Greet <--DO_NOT_TOUCH!--> friend");
        copied.Source.ArgsOrder.ShouldBe("2-1");
        copied.Source.ArgsId.ShouldBe("1-1");
        copied.Status.ShouldBe(TranslationStatus.Untranslated);
        copied.IntroducedInVersion.ShouldBe(versionId);
    }

    [Fact]
    public async Task ExecuteInTransaction_WhenFirstCommitFailsTransiently_ShouldRetryAndPersistTheWholeUnit()
    {
        // Arrange: the first commit fails transiently, so the strategy re-runs the unit. Without the
        // deferred accept in ExecuteInTransactionAsync the retry would drop the tracked version flag.
        // The context is built by hand to attach the interceptor, with the production retry settings.
        GameVersionId versionId = await SeedVersionAsync("48.0");

        string connectionString;
        using (IServiceScope seedScope = _factory.Services.CreateScope())
        {
            connectionString = seedScope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>()
                .Database.GetConnectionString()!;
        }

        FailFirstCommitInterceptor interceptor = new();
        DbContextOptions<ApplicationWriteDbContext> options =
            new DbContextOptionsBuilder<ApplicationWriteDbContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(
                    maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(10), errorCodesToAdd: null))
                .AddInterceptors(interceptor)
                .Options;

        await using ApplicationWriteDbContext dbContext = new(options);
        BulkTranslationInserter inserter = new(dbContext);

        // A tracked change plus a COPY, as one unit.
        GameVersion version = await dbContext.GameVersions.SingleAsync(row => row.Id == versionId);
        version.MarkAsProcessed();
        List<Translation> rows = [NewUntranslated(20, "Twenty", versionId)];

        // Act
        await dbContext.ExecuteInTransactionAsync(transactionToken => inserter.InsertAsync(AsStream(rows), transactionToken));

        // Assert: the retry happened, and both halves survived it.
        interceptor.CommitAttempts.ShouldBeGreaterThanOrEqualTo(2);
        (await CountTranslationsAsync()).ShouldBe(1);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Processed);
    }

    // Fails the first commit with SQLSTATE 40001, which the Npgsql strategy retries.
    private sealed class FailFirstCommitInterceptor : DbTransactionInterceptor
    {
        private int _commitAttempts;

        public int CommitAttempts => _commitAttempts;

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _commitAttempts) == 1)
            {
                throw new PostgresException("simulated transient commit failure", "ERROR", "ERROR", "40001");
            }

            return base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
        }
    }

    private static MultipartFormDataContent LargeExportContent(int rowCount)
    {
        StringBuilder builder = new(rowCount * 40);
        for (int gossipId = 1; gossipId <= rowCount; gossipId++)
        {
            builder.Append(FileId).Append("||").Append(gossipId).Append("||Source text ")
                .Append(gossipId).Append("||NULL||NULL||1\n");
        }

        return TextContent(builder.ToString());
    }

    // The version pointers carry foreign keys (#355), so the version must exist.
    private static Translation NewUntranslated(int gossipId, string text, GameVersionId versionId)
        => Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(text, argsOrder: null, argsId: null).Value,
            versionId,
            DateTimeOffset.UtcNow).Value;

    // Re-enumerating restarts it, as the retrying strategy needs.
    private static async IAsyncEnumerable<Translation> AsStream(IReadOnlyList<Translation> translations)
    {
        await Task.Yield();
        foreach (Translation translation in translations)
        {
            yield return translation;
        }
    }

    private WebApplicationFactory<Program> WithUploadLimit(long maxUploadBytes) =>
        _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configBuilder) =>
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Import:MaxUploadBytes"] = maxUploadBytes.ToString(CultureInfo.InvariantCulture)
                })));

    private WebApplicationFactory<Program> WithApplyChunkSize(int applyChunkSize) =>
        _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configBuilder) =>
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Import:ApplyChunkSize"] = applyChunkSize.ToString(CultureInfo.InvariantCulture)
                })));

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync();
        using JsonDocument document = await JsonDocument.ParseAsync(stream);
        return document.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    [Fact]
    public async Task Import_SevenColumnExportWithMatchingDigests_ShouldImportExactlyLikeSixColumns()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(DigestedLine(1, "Alpha"), DigestedLine(2, "Beta")));
        ImportSummary? summary = await response.Content.ReadFromJsonAsync<ImportSummary>();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldNotBeNull();
        summary.Added.ShouldBe(2);
        (await GetTranslationAsync(1))!.Source.Text.ShouldBe("Alpha");
        (await GetTranslationAsync(2))!.Source.Text.ShouldBe("Beta");
    }

    [Fact]
    public async Task Import_SevenColumnExportWithAWrongDigest_ShouldReturn422AndPersistNothing()
    {
        // Arrange: a wrong file or a digest drift fails the whole upload here (ADR-0047 §2), never as
        // `source moved` on a player's machine.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(DigestedLine(1, "Alpha"), WronglyDigestedLine(2, "Beta")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("Import.ParseFailed");
        (await CountTranslationsAsync()).ShouldBe(0);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Theory]
    [InlineData("Gamma||NULL||NULL||1||07d5d1c399f552f", "07d5d1c399f552f")]
    [InlineData("Gamma||NULL||NULL||1||07d5d1c399f552fg", "07d5d1c399f552fg")]
    public async Task Import_ExportWithADamagedDigest_ShouldReturn422NamingTheLineAndPersistNothing(
        string damagedColumns, string expectedValue)
    {
        // Arrange: the row reads as a six-column one, so without a check "||NULL" becomes part of its English.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(DigestedLine(1, "Alpha"), $"{FileId}||2||{damagedColumns}"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("Import.ParseFailed");
        (await response.Content.ReadAsStringAsync()).ShouldContain(
            $"line 2: The approved column '{expectedValue}' is neither 0 nor 1. "
            + "A source_digest that is not 16 hex characters is read as this column too.");
        (await CountTranslationsAsync()).ShouldBe(0);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Theory]
    [InlineData("Gamma||NULL||NULL||1||0")]
    [InlineData("Moria||NULL||NULL||1||1")]
    [InlineData("Gamma||NULL||NULL||1")]
    public async Task Import_ExportWithARowThatLostItsDigest_ShouldReturn422NamingTheLineAndPersistNothing(
        string damagedColumns)
    {
        // Arrange: each of these is a legal six-column row, so only the other row shows the damage.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(DigestedLine(1, "Alpha"), $"{FileId}||2||{damagedColumns}"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("Import.ParseFailed");
        (await response.Content.ReadAsStringAsync()).ShouldContain(
            "line 2: The row has no source_digest, but line 1 has one. In an export every row has it or none does.");
        (await CountTranslationsAsync()).ShouldBe(0);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_ExportWhoseFirstRowLostItsDigest_ShouldReturn422NamingTheFirstLineAndPersistNothing()
    {
        // Arrange
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(Line(1, "Alpha"), DigestedLine(2, "Beta")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("Import.ParseFailed");
        (await response.Content.ReadAsStringAsync()).ShouldContain(
            "line 1: The row has no source_digest, but line 2 has one. In an export every row has it or none does.");
        (await CountTranslationsAsync()).ShouldBe(0);
        (await GetVersionStatusAsync(versionId)).ShouldBe(GameVersionStatus.Unprocessed);
    }

    [Fact]
    public async Task Import_ExportWithARefusedRowAfterTheRowThatLostItsDigest_ShouldNameTheLowestDamagedLine()
    {
        // Arrange: line 2 is refused first, because the damage of line 1 shows only on line 3.
        GameVersionId versionId = await SeedVersionAsync("48.0");
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsync(
            ImportRoute(versionId),
            ExportContent(Line(1, "Alpha"), $"{FileId}||2||Beta||NULL||NULL||7", DigestedLine(3, "Gamma")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("at least 2 unparseable line(s)");
        body.ShouldContain("line 1: The row has no source_digest, but line 3 has one.");
    }

    private static string ImportRoute(GameVersionId versionId)
        => $"/api/v1/game-versions/{versionId.Value}/import";

    private static string ImportRoute(GameVersionId versionId, ImportExportedTextsRequest request)
        => QueryHelpers.AddQueryString(ImportRoute(versionId), request.ToQueryParameters());

    private static string Line(int gossipId, string text) => $"{FileId}||{gossipId}||{text}||NULL||NULL||1";

    // As the CLI writes it (ADR-0047): the digest of the row's own triple.
    private static string DigestedLine(int gossipId, string text)
        => $"{Line(gossipId, text)}||{SourceHash.Compute(text, null, null).ToWireDigest()}";

    private static string WronglyDigestedLine(int gossipId, string text)
        => $"{Line(gossipId, text)}||{SourceHash.Compute(text + " (not this)", null, null).ToWireDigest()}";

    // The exporter emits identity args from the argument count, patched or not (spec 0012).
    private static string LineWithArgs(int gossipId, string text, string args) => $"{FileId}||{gossipId}||{text}||{args}||{args}||1";

    private static MultipartFormDataContent ExportContent(params string[] lines) => TextContent(string.Join('\n', lines));

    private static MultipartFormDataContent TextContent(string export) => TextContent(Encoding.UTF8.GetBytes(export));

    private static MultipartFormDataContent TextContent(byte[] export)
    {
        ByteArrayContent fileContent = new(export);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");

        return new MultipartFormDataContent { { fileContent, "file", "exported.txt" } };
    }

    private HttpClient AdminClient() => AdminClient(_factory);

    private static HttpClient AdminClient(WebApplicationFactory<Program> factory)
    {
        HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin));
        return client;
    }

    private Task<GameVersionId> SeedVersionAsync(string version) => SeedVersionAsync(version, DateTimeOffset.UtcNow);

    private async Task<GameVersionId> SeedVersionAsync(string version, DateTimeOffset detectedAt)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create(version).Value, detectedAt, []).Value;
        dbContext.GameVersions.Add(gameVersion);
        await dbContext.SaveChangesAsync();
        return gameVersion.Id;
    }

    private async Task AttachPolishAsync(int gossipId, string polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        // The submitter's foreign key target must exist (ADR-0004).
        Translator submitter = await dbContext.Translators.FirstOrDefaultAsync()
            ?? AddSubmitter(dbContext);

        Translation translation = await dbContext.Translations
            .SingleAsync(row => row.FragmentKey.FileId == FileId && row.FragmentKey.GossipId == gossipId);
        await dbContext.SaveChangesAsync();
        await dbContext.SeedProposalAsync(translation, polish, submitter.Id, DateTimeOffset.UtcNow);
    }

    private async Task ApprovePolishAsync(int gossipId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translator approver = await dbContext.Translators.FirstAsync();
        Translation translation = await dbContext.Translations
            .SingleAsync(row => row.FragmentKey.FileId == FileId && row.FragmentKey.GossipId == gossipId);
        await dbContext.SeedApprovalAsync(translation, approver.Id, DateTimeOffset.UtcNow);
    }

    private async Task ApproveInTurnAsync(int gossipId, params string[] texts)
    {
        foreach (string text in texts)
        {
            await AttachPolishAsync(gossipId, text);
            await ApprovePolishAsync(gossipId);
        }
    }

    private async Task ApproveLiveTextAgainAsync(int gossipId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translator approver = await dbContext.Translators.FirstAsync();
        Translation translation = await dbContext.Translations
            .SingleAsync(row => row.FragmentKey.FileId == FileId && row.FragmentKey.GossipId == gossipId);
        await dbContext.SeedApprovalAgainAsync(translation, approver.Id, DateTimeOffset.UtcNow);
    }

    private async Task RestoreOlderTextAsync(int gossipId, string olderText)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translator approver = await dbContext.Translators.FirstAsync();
        Translation translation = await dbContext.Translations
            .SingleAsync(row => row.FragmentKey.FileId == FileId && row.FragmentKey.GossipId == gossipId);
        TranslationProposal older = await dbContext.Set<TranslationProposal>()
            .AsNoTracking()
            .SingleAsync(proposal => proposal.TranslationId == translation.Id && proposal.Text.Value == olderText);
        await dbContext.SeedRestoreAsync(translation, older, approver.Id, DateTimeOffset.UtcNow);
    }

    private static Translator AddSubmitter(ApplicationWriteDbContext dbContext)
    {
        Translator submitter = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, DateTimeOffset.UtcNow).Value;
        dbContext.Translators.Add(submitter);
        return submitter;
    }

    private async Task<Translation?> GetTranslationAsync(int gossipId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.FragmentKey.FileId == FileId && row.FragmentKey.GossipId == gossipId);
    }

    private async Task<int> CountTranslationsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations.CountAsync();
    }

    private async Task<GameVersionStatus> GetVersionStatusAsync(GameVersionId versionId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        GameVersion version = await dbContext.GameVersions.AsNoTracking().SingleAsync(row => row.Id == versionId);
        return version.Status;
    }

    private async Task InsertAndDeleteControlRowAsync(GameVersionId versionId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation controlRow = NewUntranslated(1, "Control row", versionId);
        dbContext.Translations.Add(controlRow);
        await dbContext.SaveChangesAsync();
        dbContext.Translations.Remove(controlRow);
        await dbContext.SaveChangesAsync();
    }
}
