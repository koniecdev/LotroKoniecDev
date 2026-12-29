using System.Net.Http.Headers;
using System.Text;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.Contracts.Progress;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.Settings;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

/// <summary>
/// The step for the old rows with nothing to translate (#1822) against real PostgreSQL. An old row comes from
/// an import and then the rollback statement of the runbook, which leaves rows as they were before #1421.
/// </summary>
[Collection("TranslationApi")]
public sealed class NothingToTranslateMarkerTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const int NextFileId = 620756993;
    private const string Polish = "Zostaw to";

    /// <summary>Word for word the one in <c>docs/deployment/runbook.md</c>.</summary>
    private const string RollbackStatement =
        "UPDATE translation.\"Translations\" SET \"Status\" = 'Untranslated' WHERE \"Status\" = 'NothingToTranslate'";

    private static readonly DateTimeOffset Now = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;
    private TranslatorId _seederId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\", "
            + "translation.\"TranslationArtifacts\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(seeder);
        await dbContext.SaveChangesAsync();
        _seederId = seeder.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Mark_WithOldRowsOverSeveralPages_ShouldMarkEveryRowTheRuleMatchesAndNoOther()
    {
        // Arrange: pages of two. The third page has nothing to mark, one file is split over pages, and the next
        // file starts again at a lower gossip id.
        await SeedOldRowsAsync(
            Line(1, " "), Line(2, "Alpha"), Line(3, "...[ps]"), Line(4, "TBD"), Line(5, "Beta"), Line(6, "Gamma"),
            Line(1, "", NextFileId), Line(2, "Delta", NextFileId), Line(3, "DNT - Blah!", NextFileId));
        await using WebApplicationFactory<Program> host = CreateHost();

        // Act
        NothingToTranslateMarking marking = await MarkAsync(host);

        // Assert
        marking.ShouldBe(new NothingToTranslateMarking(CheckedRows: 9, ChangedRows: 5));
        (await ReadRowsAsync())
            .Where(row => row.Status == TranslationStatus.NothingToTranslate)
            .Select(row => (row.FragmentKey.FileId, row.FragmentKey.GossipId))
            .ShouldBe([(FileId, 1L), (FileId, 3L), (FileId, 4L), (NextFileId, 1L), (NextFileId, 3L)]);
    }

    [Fact]
    public async Task Mark_WithRowsThatHavePolish_ShouldLeaveThemAsTheyAre()
    {
        // Arrange: every English matches the rule. Row 1 waits, row 2 is approved, row 3 needs a review.
        await SeedOldRowsAsync(Line(1, "..."), Line(2, "TBD"), Line(3, "."), Line(4, " "));
        await ProposeAsync(1);
        await ProposeAsync(2);
        await ApproveAsync(2);
        await ProposeAsync(3);
        await ApproveAsync(3);
        await ImportAsync("48.1", Line(1, "..."), Line(2, "TBD"), Line(3, ".."), Line(4, " "));
        IReadOnlyList<RowState> withPolish = (await ReadRowStatesAsync()).Where(row => row.GossipId <= 3).ToList();
        await using WebApplicationFactory<Program> host = CreateHost();

        // Act
        NothingToTranslateMarking marking = await MarkAsync(host);

        // Assert
        marking.ShouldBe(new NothingToTranslateMarking(CheckedRows: 1, ChangedRows: 1));
        withPolish.Select(row => row.Status)
            .ShouldBe([TranslationStatus.Draft, TranslationStatus.Approved, TranslationStatus.NeedsReview]);
        IReadOnlyList<RowState> rows = await ReadRowStatesAsync();
        rows.Where(row => row.GossipId <= 3).ShouldBe(withPolish);
        rows[3].Status.ShouldBe(TranslationStatus.NothingToTranslate);
    }

    [Fact]
    public async Task Mark_ASecondTime_ShouldChangeNothing()
    {
        // Arrange
        await SeedOldRowsAsync(Line(1, "..."), Line(2, "Alpha"), Line(3, " "));
        await using WebApplicationFactory<Program> host = CreateHost();
        await MarkAsync(host);
        IReadOnlyList<RowState> afterTheFirstRun = await ReadRowStatesAsync();

        // Act
        NothingToTranslateMarking marking = await MarkAsync(host);

        // Assert
        marking.ShouldBe(new NothingToTranslateMarking(CheckedRows: 1, ChangedRows: 0));
        (await ReadRowStatesAsync()).ShouldBe(afterTheFirstRun);
    }

    [Fact]
    public async Task Mark_ARemovedRowThatComesBackLater_ShouldKeepItOffTheTranslatorsList()
    {
        // Arrange
        await ImportAsync("48.0", Line(1, "..."), Line(2, "Alpha"));
        await ImportAsync("48.1", Line(2, "Alpha"));
        await _factory.ExecuteSqlAsync(RollbackStatement);
        await using WebApplicationFactory<Program> host = CreateHost();

        // Act
        NothingToTranslateMarking marking = await MarkAsync(host);
        bool removedWhenMarked = (await ReadRowsAsync())[0].IsRemoved;
        await ImportAsync("48.2", Line(1, "..."), Line(2, "Alpha"));

        // Assert
        marking.ChangedRows.ShouldBe(1);
        removedWhenMarked.ShouldBeTrue();
        Translation row = (await ReadRowsAsync())[0];
        row.IsRemoved.ShouldBeFalse();
        row.Status.ShouldBe(TranslationStatus.NothingToTranslate);
    }

    [Fact]
    public async Task Mark_WhenAnotherSaveChangesARowOfTheSecondPage_ShouldStopAndKeepThatPolishAndTheFirstPage()
    {
        // Arrange
        await SeedOldRowsAsync(Line(1, "..."), Line(2, "TBD"), Line(3, " "), Line(4, ".."));
        OtherWriteBeforeTheRowIsSaved parallelSave = await ParallelSaveOfAsync(gossipId: 3);
        await using WebApplicationFactory<Program> host = CreateHost(parallelSave);

        // Act
        Func<Task> mark = () => MarkAsync(host);

        // Assert
        await mark.ShouldThrowAsync<DbUpdateConcurrencyException>();
        IReadOnlyList<Translation> rows = await ReadRowsAsync();
        rows.Select(row => row.Status).ShouldBe(
        [
            TranslationStatus.NothingToTranslate,
            TranslationStatus.NothingToTranslate,
            TranslationStatus.Draft,
            TranslationStatus.Untranslated
        ]);
        rows[2].TranslatedText.ShouldBe(Polish);
    }

    [Fact]
    public async Task Mark_AfterARunThatStopped_ShouldMarkTheRestAndKeepThePolish()
    {
        // Arrange
        await SeedOldRowsAsync(Line(1, "..."), Line(2, "TBD"), Line(3, " "), Line(4, ".."));
        OtherWriteBeforeTheRowIsSaved parallelSave = await ParallelSaveOfAsync(gossipId: 3);
        await using WebApplicationFactory<Program> host = CreateHost(parallelSave);
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => MarkAsync(host));

        // Act
        NothingToTranslateMarking marking = await MarkAsync(host);

        // Assert
        marking.ShouldBe(new NothingToTranslateMarking(CheckedRows: 1, ChangedRows: 1));
        IReadOnlyList<Translation> rows = await ReadRowsAsync();
        rows[2].Status.ShouldBe(TranslationStatus.Draft);
        rows[3].Status.ShouldBe(TranslationStatus.NothingToTranslate);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    public async Task Mark_WhenTheAnswerToACommitIsLost_ShouldSaveThePageOnceAndGoOn(bool afterTheCommit, int commits)
    {
        // Arrange: two pages, so a commit that did not land is the only third one.
        await SeedOldRowsAsync(Line(1, "..."), Line(2, "TBD"), Line(3, " "));
        LoseTheFirstCommit lostCommit = new(afterTheCommit, WritesTranslations);
        await using WebApplicationFactory<Program> host = CreateHost(lostCommit);

        // Act
        NothingToTranslateMarking marking = await MarkAsync(host);

        // Assert
        lostCommit.Commits.ShouldBe(commits);
        marking.ShouldBe(new NothingToTranslateMarking(CheckedRows: 3, ChangedRows: 3));
        (await ReadRowsAsync()).ShouldAllBe(row => row.Status == TranslationStatus.NothingToTranslate);
    }

    [Fact]
    public async Task Mark_WhenACommitAnswerIsLostOnAPageThatStartsWithEnglishText_ShouldSaveThePageOnceAndGoOn()
    {
        // Arrange: the step leaves row 1 as it is, so only row 2 can show that the commit landed.
        await SeedOldRowsAsync(Line(1, "Alpha"), Line(2, "..."));
        LoseTheFirstCommit lostCommit = new(afterTheCommit: true, WritesTranslations);
        await using WebApplicationFactory<Program> host = CreateHost(lostCommit);

        // Act
        NothingToTranslateMarking marking = await MarkAsync(host);

        // Assert
        lostCommit.Commits.ShouldBe(1);
        marking.ShouldBe(new NothingToTranslateMarking(CheckedRows: 2, ChangedRows: 1));
        (await ReadRowsAsync()).Select(row => row.Status)
            .ShouldBe([TranslationStatus.Untranslated, TranslationStatus.NothingToTranslate]);
    }

    [Fact]
    public async Task Mark_WhenACommitDoesNotLandWhileOtherRowsHaveTheStatus_ShouldWriteThePageAgain()
    {
        // Arrange: row 2 comes with a new import and has the status already, as the rows of an earlier page do.
        // Only a row of this page can show that the commit of this page landed.
        await SeedOldRowsAsync(Line(1, "..."));
        await ImportAsync("48.1", Line(1, "..."), Line(2, "TBD"));
        LoseTheFirstCommit lostCommit = new(afterTheCommit: false, WritesTranslations);
        await using WebApplicationFactory<Program> host = CreateHost(lostCommit);

        // Act
        NothingToTranslateMarking marking = await MarkAsync(host);

        // Assert
        lostCommit.Commits.ShouldBe(2);
        marking.ShouldBe(new NothingToTranslateMarking(CheckedRows: 1, ChangedRows: 1));
        (await ReadRowsAsync()).ShouldAllBe(row => row.Status == TranslationStatus.NothingToTranslate);
    }

    [Fact]
    public async Task Mark_OnARowTheRuleMatches_ShouldStampTheTimeOfTheRun()
    {
        // Arrange
        await SeedOldRowsAsync(Line(1, "..."));
        await using WebApplicationFactory<Program> host = CreateHost();
        DateTimeOffset beforeTheRun = DateTimeOffset.UtcNow;

        // Act
        await MarkAsync(host);

        // Assert
        (await ReadRowsAsync())[0].UpdatedAt.ShouldBeInRange(beforeTheRun, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Mark_OverSeveralPages_ShouldHoldOnePageInMemoryAtATime()
    {
        // Arrange
        await SeedOldRowsAsync(Line(1, "..."), Line(2, "TBD"), Line(3, " "), Line(4, ".."), Line(5, "."));
        CountTrackedRows trackedRows = new();
        await using WebApplicationFactory<Program> host = CreateHost(trackedRows);

        // Act
        await MarkAsync(host);

        // Assert
        trackedRows.AtEachSave.ShouldBe([2, 2, 1]);
    }

    [Fact]
    public async Task Mark_AfterTheFirstPage_ShouldAskInTheFormThatStartsAtTheLastKeyInTheIndex()
    {
        // Arrange: only the SQL shows whether a page starts at its key or walks the index from the start.
        await SeedOldRowsAsync(Line(1, "Alpha"), Line(2, "Beta"), Line(3, "Gamma"));
        await using WebApplicationFactory<Program> host = CreateHost();
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        await MarkAsync(host);

        // Assert
        IReadOnlyList<string> pages = _factory.WriteContextSqlRecorder.Commands
            .Where(command => command.Contains("LIMIT", StringComparison.Ordinal))
            .ToList();
        pages.Count.ShouldBe(3);
        pages[0].ShouldNotContain("\"FileId\" >= ");
        pages.Skip(1).ShouldAllBe(command => command.Contains("\"FileId\" >= ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Mark_WithRowsTheRuleMatches_ShouldTakeThemOutOfThePublicTotal()
    {
        // Arrange
        await SeedOldRowsAsync(Line(1, "Alpha"), Line(2, "..."), Line(3, "TBD"));
        await using WebApplicationFactory<Program> host = CreateHost();
        int totalBefore = await PublicTotalAfterARefreshAsync();

        // Act
        await MarkAsync(host);

        // Assert: the step runs in another host, so the running API shows it only after its next refresh.
        totalBefore.ShouldBe(3);
        (await PublicTotalAfterARefreshAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Start_WithTheWord_ShouldMarkTheRowsAndExitWithZero()
    {
        // Arrange
        await SeedOldRowsAsync(Line(1, "..."), Line(2, "Alpha"));

        // Act
        ApiProcessResult result = await ApiProcess.RunAsync(ConnectionString(), "mark-nothing-to-translate");

        // Assert
        result.ExitCode.ShouldBe(0, result.Output + result.Error);
        string lastLine = result.Output.TrimEnd().Split('\n')[^1];
        lastLine.ShouldContain("Done: checked");
        lastLine.ShouldContain("\"CheckedRows\":2,\"ChangedRows\":1");
        (await ReadRowsAsync()).Select(row => row.Status)
            .ShouldBe([TranslationStatus.NothingToTranslate, TranslationStatus.Untranslated]);
    }

    [Fact]
    public async Task Start_WithTheWordMistyped_ShouldStartNothingAndExitWithOne()
    {
        // Arrange
        await SeedOldRowsAsync(Line(1, "..."));

        // Act
        ApiProcessResult result = await ApiProcess.RunAsync(ConnectionString(), "--mark-nothing-to-translate");

        // Assert
        result.ExitCode.ShouldBe(1, result.Output + result.Error);
        result.Output.ShouldContain("Unknown start argument");
        (await ReadRowsAsync())[0].Status.ShouldBe(TranslationStatus.Untranslated);
    }

    [Fact]
    public async Task Start_WithTheWordAndNoDatabase_ShouldLogTheFailureAndExitWithOneWithoutACrash()
    {
        // Arrange: nothing listens on port 1.
        string unreachable = new NpgsqlConnectionStringBuilder(ConnectionString()) { Port = 1 }.ConnectionString;

        // Act
        ApiProcessResult result = await ApiProcess.RunAsync(unreachable, "mark-nothing-to-translate");

        // Assert
        result.ExitCode.ShouldBe(1, result.Output + result.Error);
        result.Output.ShouldContain("TranslationSystem terminated unexpectedly");
        result.Error.ShouldBeEmpty();
    }

    public NothingToTranslateMarkerTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static string Line(long gossipId, string text, int fileId = FileId) =>
        $"{fileId}||{gossipId}||{text}||NULL||NULL||1";

    private static async Task<NothingToTranslateMarking> MarkAsync(WebApplicationFactory<Program> host)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NothingToTranslateMarker>().MarkAsync(CancellationToken.None);
    }

    private async Task<int> PublicTotalAfterARefreshAsync()
    {
        _factory.Services.GetRequiredService<ITranslationFileRebuildScheduler>().Schedule(SupportedLanguages.Polish);
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        PublicProgressResponse? progress =
            await _factory.CreateClient().GetFromJsonAsync<PublicProgressResponse>("/api/v1/progress");
        return progress.ShouldNotBeNull().Total;
    }

    /// <summary>The API host with pages of two rows, so a few rows already cross a page border.</summary>
    private WebApplicationFactory<Program> CreateHost(IInterceptor? interceptor = null)
    {
        WebApplicationFactory<Program> host = interceptor is null
            ? _factory
            : _factory.WithWriteContextInterceptor(interceptor);

        return host.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configBuilder) =>
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?> { ["Import:ApplyChunkSize"] = "2" })));
    }

    private string ConnectionString() =>
        _factory.Services.GetRequiredService<IOptions<ConnectionStringSettings>>().Value.TranslationDatabase;

    private async Task SeedOldRowsAsync(params string[] lines)
    {
        await ImportAsync("48.0", lines);
        await _factory.ExecuteSqlAsync(RollbackStatement);
    }

    private async Task ImportAsync(string version, params string[] lines)
    {
        GameVersionId versionId = await SeedVersionAsync(version);
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin));
        ByteArrayContent file = new(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using MultipartFormDataContent form = new() { { file, "file", "exported.txt" } };

        HttpResponseMessage response = await client.PostAsync(
            $"/api/v1/game-versions/{versionId.Value}/import?allowMassRemoval=true", form);
        response.EnsureSuccessStatusCode();
    }

    private async Task<GameVersionId> SeedVersionAsync(string version)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create(version).Value, DateTimeOffset.UtcNow, []).Value;
        dbContext.GameVersions.Add(gameVersion);
        await dbContext.SaveChangesAsync();
        return gameVersion.Id;
    }

    private async Task ProposeAsync(long gossipId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await RowAsync(dbContext, gossipId, cancellationToken);
        await dbContext.SeedProposalAsync(row, Polish, _seederId, DateTimeOffset.UtcNow);
    }

    private async Task ApproveAsync(long gossipId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await RowAsync(dbContext, gossipId, CancellationToken.None);
        await dbContext.SeedApprovalAsync(row, _seederId, DateTimeOffset.UtcNow);
    }

    private async Task<OtherWriteBeforeTheRowIsSaved> ParallelSaveOfAsync(long gossipId)
    {
        TranslationId rowId = await _factory.TranslationIdOfAsync(FileId, gossipId);
        return new OtherWriteBeforeTheRowIsSaved(rowId.Value, cancellationToken => ProposeAsync(gossipId, cancellationToken));
    }

    private static Task<Translation> RowAsync(
        ApplicationWriteDbContext dbContext,
        long gossipId,
        CancellationToken cancellationToken) =>
        dbContext.Translations.SingleAsync(
            row => row.FragmentKey.FileId == FileId && row.FragmentKey.GossipId == gossipId, cancellationToken);

    // The step accepts its changes only after the commit, so they are still Modified at the commit.
    private static bool WritesTranslations(DbContext context) =>
        context.ChangeTracker.Entries<Translation>().Any(entry => entry.State == EntityState.Modified);

    private async Task<IReadOnlyList<Translation>> ReadRowsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations
            .AsNoTracking()
            .OrderBy(row => row.FragmentKey.FileId)
            .ThenBy(row => row.FragmentKey.GossipId)
            .ToListAsync();
    }

    private async Task<IReadOnlyList<RowState>> ReadRowStatesAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations
            .AsNoTracking()
            .OrderBy(row => row.FragmentKey.FileId)
            .ThenBy(row => row.FragmentKey.GossipId)
            .Select(row => new RowState(
                row.FragmentKey.GossipId, row.Status, row.TranslatedText, row.UpdatedAt, EF.Property<uint>(row, "xmin")))
            .ToListAsync();
    }

    /// <summary>With <c>xmin</c>, so a write that puts the same values back still shows.</summary>
    private sealed record RowState(
        long GossipId, TranslationStatus Status, string? TranslatedText, DateTimeOffset UpdatedAt, uint RowVersion);

    private sealed class CountTrackedRows : SaveChangesInterceptor
    {
        private readonly List<int> _atEachSave = [];

        public IReadOnlyList<int> AtEachSave => _atEachSave;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            _atEachSave.Add(eventData.Context!.ChangeTracker.Entries<Translation>().Count());
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
