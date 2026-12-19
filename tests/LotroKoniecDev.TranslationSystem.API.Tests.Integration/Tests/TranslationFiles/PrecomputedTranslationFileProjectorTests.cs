using System.Net.Http.Headers;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.TranslationFiles;

/// <summary>
/// Pins the projector's writes against real PostgreSQL (PERF-04): the first build inserts, every later
/// one is a single UPDATE that never reads the old content. Only the recorded SQL can show that.
/// </summary>
[Collection("TranslationApi")]
public sealed class PrecomputedTranslationFileProjectorTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string Route = "/api/v1/translation-files/pl";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _submitterId;

    public PrecomputedTranslationFileProjectorTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator submitter = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(submitter);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _submitterId = submitter.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Rebuild_OnFirstBuild_ShouldInsertTheArtifactRow()
    {
        // Arrange
        await SeedApprovedAsync(gossipId: 1, polish: "Alfa");
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        await RebuildAsync();

        // Assert
        HttpResponseMessage download = await _factory.CreateClient().GetAsync(Route);
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await download.Content.ReadAsStringAsync()).ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        _factory.WriteContextSqlRecorder.Commands
            .ShouldContain(command => command.Contains("INSERT INTO translation.\"TranslationArtifacts\""));
    }

    [Fact]
    public async Task Rebuild_WhenArtifactExists_ShouldRefreshInPlaceWithoutFetchingPreviousContent()
    {
        // Arrange
        await SeedApprovedAsync(gossipId: 1, polish: "Alfa");
        await RebuildAsync();
        await SeedApprovedAsync(gossipId: 2, polish: "Beta");
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        await RebuildAsync();

        // Assert: one UPDATE, and no SELECT on the artifact table.
        HttpResponseMessage download = await _factory.CreateClient().GetAsync(Route);
        string body = await download.Content.ReadAsStringAsync();
        body.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        body.ShouldContain($"{FileId}||2||Beta||NULL||NULL||1");

        IReadOnlyList<string> commands = _factory.WriteContextSqlRecorder.Commands;
        commands.ShouldContain(command => command.Contains("UPDATE translation.\"TranslationArtifacts\""));
        commands.ShouldAllBe(command =>
            !(command.Contains("SELECT") && command.Contains("\"TranslationArtifacts\"")));
        commands.ShouldAllBe(command => !command.Contains("INSERT INTO translation.\"TranslationArtifacts\""));
    }

    [Fact]
    public async Task Rebuild_ShouldStampEachRowWithTheDigestOfItsEnglishSourceNotItsPolish()
    {
        // Arrange: the digest must describe the English (ADR-0047 §2). Backwards, the file looks fine
        // but every player's patcher reports "source moved".
        await SeedApprovedAsync(gossipId: 1, polish: "Alfa", english: "Alpha source");

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        string englishDigest = SourceHash.Compute("Alpha source", null, null).ToWireDigest();

        body.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1||{englishDigest}\r\n");
        body.ShouldNotContain(SourceHash.Compute("Alfa", null, null).ToWireDigest());
    }

    [Fact]
    public async Task Rebuild_ForARowWithArgumentColumns_ShouldHashTheSourcesOwnArgumentColumns()
    {
        // Arrange: the args are part of the triple.
        await SeedApprovedAsync(gossipId: 2, polish: "Beta", english: "Beta source", argsOrder: "1-2", argsId: "1-2");

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();

        body.ShouldContain(
            $"{FileId}||2||Beta||1-2||1-2||1||{SourceHash.Compute("Beta source", "1-2", "1-2").ToWireDigest()}\r\n");
    }

    [Fact]
    public async Task Rebuild_RowApprovedTwiceWithDifferentTexts_ShouldListTheOlderTextRightAfterTheRow()
    {
        // Arrange: #1728. A copy of the patcher with no ledger must still recognise "Zarzadzaj Wtyczkami"
        // as our own earlier write (ADR-0047, amendment of 2026-12-19).
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = NewRow(gossipId: 1, english: "Manage Plugins");
        await dbContext.SeedApprovedTextAsync(row, "Zarzadzaj Wtyczkami", _submitterId, _submitterId, Now);
        await dbContext.SeedApprovedTextAsync(row, "Panel Wtyczek", _submitterId, _submitterId, Now.AddDays(7));

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        body.ShouldBe(
            $"{FileId}||1||Panel Wtyczek||NULL||NULL||1||{SourceHash.Compute("Manage Plugins", null, null).ToWireDigest()}\r\n"
            + $"#older||{FileId}||1||{ExportFormDigest("Zarzadzaj Wtyczkami")}\r\n");
    }

    [Fact]
    public async Task Rebuild_RowApprovedOnce_ShouldWriteNoOlderLine()
    {
        // Arrange
        await SeedApprovedAsync(gossipId: 1, polish: "Alfa", english: "Alpha source");

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        body.ShouldNotContain("#older");
    }

    [Fact]
    public async Task Rebuild_OlderTextEqualToTheEnglish_ShouldNotBeListed()
    {
        // Arrange: row 620756998/88697111 of #1728. "Westfold" was once left in English; the patcher already
        // admits a fragment that holds the English, so listing it would add nothing.
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = NewRow(gossipId: 1, english: "Westfold");
        await dbContext.SeedApprovedTextAsync(row, "Westfold", _submitterId, _submitterId, Now);
        await dbContext.SeedApprovedTextAsync(row, "Zachodnia Bruzda", _submitterId, _submitterId, Now.AddDays(1));

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        body.ShouldContain($"{FileId}||1||Zachodnia Bruzda||");
        body.ShouldNotContain("#older");
    }

    [Fact]
    public async Task Rebuild_AfterAnEnglishChange_ShouldListOnlyTheTextsApprovedSinceThatVersionWasRegistered()
    {
        // Arrange: the cutoff the owner chose on 2026-12-19. "Pierwszy" was written for the old English, so it
        // must never open a fragment that holds the new one; "Drugi" was written for the current English.
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = NewRow(gossipId: 1, english: "Old English");
        await dbContext.SeedApprovedTextAsync(row, "Pierwszy", _submitterId, _submitterId, Now);

        GameVersion changingVersion = GameVersion.Create(LotroNotationVersion.Create("48.1").Value, Now.AddHours(1)).Value;
        dbContext.GameVersions.Add(changingVersion);
        await dbContext.SaveChangesAsync();
        row.ApplySourceChange(TranslationSource.Create("New English", null, null).Value, changingVersion.Id, Now.AddHours(2));
        await dbContext.SaveChangesAsync();

        await dbContext.SeedApprovedTextAsync(row, "Drugi", _submitterId, _submitterId, Now.AddHours(3));
        await dbContext.SeedApprovedTextAsync(row, "Trzeci", _submitterId, _submitterId, Now.AddHours(4));

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        body.ShouldContain($"#older||{FileId}||1||{ExportFormDigest("Drugi")}\r\n");
        body.ShouldNotContain(ExportFormDigest("Pierwszy"));
    }

    [Fact]
    public async Task Rebuild_SeveralOlderTexts_ShouldListThemSortedOrdinallyWithoutDuplicates()
    {
        // Arrange: the same data must always give the same bytes, or every rebuild would move the ETag.
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = NewRow(gossipId: 1, english: "English");
        await dbContext.SeedApprovedTextAsync(row, "Pierwszy", _submitterId, _submitterId, Now);
        await dbContext.SeedApprovedTextAsync(row, "Drugi", _submitterId, _submitterId, Now.AddMinutes(1));
        await dbContext.SeedApprovedTextAsync(row, "Pierwszy", _submitterId, _submitterId, Now.AddMinutes(2));
        await dbContext.SeedApprovedTextAsync(row, "Trzeci", _submitterId, _submitterId, Now.AddMinutes(3));

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        string[] expected = [.. new[] { ExportFormDigest("Pierwszy"), ExportFormDigest("Drugi") }.Order(StringComparer.Ordinal)];
        body.ShouldContain($"#older||{FileId}||1||{expected[0]}||{expected[1]}\r\n");
    }

    [Fact]
    public async Task Rebuild_ForARowWithArgumentColumns_ShouldHashOlderTextsWithIdentityArgsCountedFromTheEnglish()
    {
        // Arrange: the patcher hashes a fragment with 1-2-…-n from its own argument count, whatever order the
        // row's columns carry (#1532 may put a translator's order into the file's column).
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = NewRow(
            gossipId: 1,
            english: "Gain <--DO_NOT_TOUCH!--> gold and <--DO_NOT_TOUCH!--> silver",
            argsOrder: "2-1",
            argsId: "2-1");
        await dbContext.SeedApprovedTextAsync(row, "Masz <--DO_NOT_TOUCH!--> zlota i <--DO_NOT_TOUCH!--> srebra", _submitterId, _submitterId, Now);
        await dbContext.SeedApprovedTextAsync(row, "Zdobywasz <--DO_NOT_TOUCH!--> zlota i <--DO_NOT_TOUCH!--> srebra", _submitterId, _submitterId, Now.AddMinutes(1));

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        body.ShouldContain(
            $"#older||{FileId}||1||{SourceHash.ComputeExportForm("Masz <--DO_NOT_TOUCH!--> zlota i <--DO_NOT_TOUCH!--> srebra", 2).ToWireDigest()}\r\n");
    }

    [Fact]
    public async Task Rebuild_RowBackInReviewAfterAnEnglishChange_ShouldWriteNeitherTheRowNorAnOlderLine()
    {
        // Arrange
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = NewRow(gossipId: 1, english: "Old English");
        await dbContext.SeedApprovedTextAsync(row, "Pierwszy", _submitterId, _submitterId, Now);
        await dbContext.SeedApprovedTextAsync(row, "Drugi", _submitterId, _submitterId, Now.AddMinutes(1));
        row.ApplySourceChange(TranslationSource.Create("New English", null, null).Value, _versionId, Now.AddMinutes(2));
        await dbContext.SaveChangesAsync();
        await SeedApprovedAsync(gossipId: 2, polish: "Inny wiersz");

        // Act
        await RebuildAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        body.ShouldNotContain($"{FileId}||1||");
        body.ShouldNotContain("#older");
    }

    [Fact]
    public async Task Rebuild_TwiceWithNoChange_ShouldKeepTheSameETag()
    {
        // Arrange: every API start rebuilds the stored file (ADR-0047, amendment of 2026-12-19), so a rebuild
        // with nothing new must not make every patcher download the file again.
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = NewRow(gossipId: 1, english: "English");
        await dbContext.SeedApprovedTextAsync(row, "Pierwszy", _submitterId, _submitterId, Now);
        await dbContext.SeedApprovedTextAsync(row, "Drugi", _submitterId, _submitterId, Now.AddMinutes(1));
        await dbContext.SeedApprovedTextAsync(row, "Trzeci", _submitterId, _submitterId, Now.AddMinutes(2));
        await RebuildAsync();
        EntityTagHeaderValue? firstETag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag;

        // Act
        await RebuildAsync();

        // Assert
        EntityTagHeaderValue? secondETag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag;
        secondETag.ShouldNotBeNull().ShouldBe(firstETag.ShouldNotBeNull());
    }

    private async Task SeedApprovedAsync(
        int gossipId,
        string polish,
        string english = "English",
        string? argsOrder = null,
        string? argsId = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translation row = Translation.CreateUntranslated(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(english, argsOrder, argsId).Value,
            _versionId,
            Now).Value;
        await dbContext.SeedApprovedTextAsync(row, polish, _submitterId, _submitterId, Now);
    }

    private Translation NewRow(int gossipId, string english, string? argsOrder = null, string? argsId = null) =>
        Translation.CreateUntranslated(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(english, argsOrder, argsId).Value,
            _versionId,
            Now).Value;

    private static string ExportFormDigest(string polish) => SourceHash.ComputeExportForm(polish, 0).ToWireDigest();

    private async Task RebuildAsync()
    {
        IPrecomputedTranslationFileProjector projector =
            _factory.Services.GetRequiredService<IPrecomputedTranslationFileProjector>();
        await projector.RebuildAsync("pl", CancellationToken.None);
    }
}
