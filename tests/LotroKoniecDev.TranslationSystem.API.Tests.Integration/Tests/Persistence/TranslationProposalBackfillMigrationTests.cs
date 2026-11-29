using System.Reflection;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// The three migrations of #1384 (spec 0014, "Backfill"), run through the context the prod migrator builds.
/// A fresh database stops before them, rows are planted with raw SQL as the previous revision stored them,
/// and then the migrations run. The shared database stays untouched.
/// </summary>
[Collection("TranslationApi")]
public sealed class TranslationProposalBackfillMigrationTests : IAsyncLifetime
{
    private const string DatabaseName = "translation_proposal_backfill_migration";
    private const int FileId = 620756992;
    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 18, 1, 6, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset UpdatedAt = new(2026, 11, 19, 7, 27, 0, TimeSpan.Zero);
    private static readonly Guid VersionId = Guid.CreateVersion7();
    private static readonly Guid SubmitterId = Guid.CreateVersion7();
    private static readonly Guid ApproverId = Guid.CreateVersion7();

    private readonly TranslationSystemApiFactory _factory;
    private ApplicationWriteDbContext _dbContext = null!;

    public async Task InitializeAsync()
    {
        // xUnit skips DisposeAsync when InitializeAsync throws, so a failed run may leave the database.
        await ExecuteOnSharedDatabaseAsync($"DROP DATABASE IF EXISTS {DatabaseName} WITH (FORCE);");
        string sharedConnectionString = await ExecuteOnSharedDatabaseAsync($"CREATE DATABASE {DatabaseName};");
        string connectionString = new NpgsqlConnectionStringBuilder(sharedConnectionString) { Database = DatabaseName }
            .ConnectionString;

        _dbContext = new ApplicationWriteDbContextDesignTimeFactory().CreateDbContext(["--connection", connectionString]);
        await _dbContext.Database.MigrateAsync(MigrationId<RemoveTrailingLineBreaksFromTranslatedText>());

        await _dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO translation."GameVersions" ("Id", "LotroNotationVersion", "Status", "DetectedAt")
            VALUES ({VersionId}, '48.0', 'Processed', {CreatedAt});
            INSERT INTO translation."Translators" ("Id", "IdentityId", "DisplayName", "Email", "ProvisionedAt")
            VALUES ({SubmitterId}, {Guid.CreateVersion7()}, 'Submitter', NULL, {CreatedAt}),
                   ({ApproverId}, {Guid.CreateVersion7()}, 'Approver', NULL, {CreatedAt});
            """);
    }

    public async Task DisposeAsync()
    {
        string connectionString = _dbContext.Database.GetConnectionString()!;
        await _dbContext.DisposeAsync();

        await using (NpgsqlConnection pooled = new(connectionString))
        {
            NpgsqlConnection.ClearPool(pooled);
        }

        await ExecuteOnSharedDatabaseAsync($"DROP DATABASE {DatabaseName} WITH (FORCE);");
    }

    [Fact]
    public async Task Migrate_ShouldGiveEveryRowWithPolishOneBackfillProposalAndTheRightPointer()
    {
        // Arrange
        await PlantAsync(1, "Szkic", "Draft");
        await PlantAsync(2, "Zatwierdzone", "Approved", ApproverId);
        await PlantAsync(3, "Do sprawdzenia", "NeedsReview", ApproverId);
        await PlantAsync(4, "Usunięte", "Approved", ApproverId, removed: true);
        await PlantAsync(5, polish: null, "Untranslated");

        // Act
        await _dbContext.Database.MigrateAsync();

        // Assert
        Dictionary<long, StoredRow> rows = await ReadRowsAsync();
        Dictionary<Guid, StoredProposal> proposals = (await ReadProposalsAsync()).ToDictionary(proposal => proposal.TranslationId);
        proposals.Count.ShouldBe(4);

        StoredProposal draft = proposals[rows[1].Id];
        draft.ShouldBe(new StoredProposal(
            draft.Id, rows[1].Id, "Szkic", SubmitterId, UpdatedAt, UpdatedAt, "Backfill", null, "Waiting", null, null));
        rows[1].WaitingProposalId.ShouldBe(draft.Id);
        rows[1].LiveProposalId.ShouldBeNull();

        StoredProposal approved = proposals[rows[2].Id];
        approved.ShouldBe(new StoredProposal(
            approved.Id, rows[2].Id, "Zatwierdzone", SubmitterId, UpdatedAt, UpdatedAt, "Backfill", null, "Approved",
            ApproverId, UpdatedAt));
        rows[2].LiveProposalId.ShouldBe(approved.Id);
        rows[2].WaitingProposalId.ShouldBeNull();

        // Today's data cannot tell whether a NeedsReview text was ever approved, so it waits (spec 0014).
        StoredProposal needsReview = proposals[rows[3].Id];
        needsReview.Outcome.ShouldBe("Waiting");
        rows[3].WaitingProposalId.ShouldBe(needsReview.Id);
        rows[3].LiveProposalId.ShouldBeNull();

        // A removed row gets its proposal too, or a later import that brings it back would bring it back frozen.
        rows[4].LiveProposalId.ShouldBe(proposals[rows[4].Id].Id);

        rows[5].WaitingProposalId.ShouldBeNull();
        rows[5].LiveProposalId.ShouldBeNull();
        rows[5].ProposalStampAt.ShouldBeNull();
    }

    [Fact]
    public async Task Migrate_ShouldStampEveryBackfilledRowFromWhatItReadAndChangeNothingTheGameFileReads()
    {
        // Arrange: polish.txt reads TranslatedText of Approved rows that are not removed, so keeping the text,
        // the status, the removal and UpdatedAt keeps the file byte-identical.
        await PlantAsync(1, "Szkic", "Draft");
        await PlantAsync(2, "Zatwierdzone", "Approved", ApproverId);
        await PlantAsync(3, "Do sprawdzenia", "NeedsReview", ApproverId);

        // Act
        await _dbContext.Database.MigrateAsync();

        // Assert
        Dictionary<long, StoredRow> rows = await ReadRowsAsync();
        rows.Values.ShouldAllBe(row => row.UpdatedAt == UpdatedAt && row.ProposalStampAt == UpdatedAt);
        (rows[1].TranslatedText, rows[1].Status, rows[1].ProposalStampNeedsReview).ShouldBe(("Szkic", "Draft", (bool?)false));
        (rows[2].TranslatedText, rows[2].Status, rows[2].ProposalStampNeedsReview).ShouldBe(("Zatwierdzone", "Approved", (bool?)false));
        (rows[3].TranslatedText, rows[3].Status, rows[3].ProposalStampNeedsReview).ShouldBe(("Do sprawdzenia", "NeedsReview", (bool?)true));
    }

    [Fact]
    public async Task Migrate_ShouldRunTheTrailingLineBreakCleaningAgainBeforeTheBackfill()
    {
        // Arrange: a row the previous revision saved with Enter before the release with #1476 (spec 0014).
        await PlantAsync(1, "Pokaż wszystko\r\n", "Approved", ApproverId);

        // Act
        await _dbContext.Database.MigrateAsync();

        // Assert
        (await ReadRowsAsync())[1].TranslatedText.ShouldBe("Pokaż wszystko");
        (await ReadProposalsAsync()).ShouldHaveSingleItem().Text.ShouldBe("Pokaż wszystko");
    }

    [Fact]
    public async Task Migrate_ARowThePreviousRevisionSavedBetweenTheFirstAndTheSecondMigration_ShouldBeBackfilledInStep()
    {
        // Arrange: the first migration commits on its own, so the previous revision can still write before the
        // backfill reads its snapshot.
        await PlantAsync(1, polish: null, "Untranslated");
        await _dbContext.Database.MigrateAsync(MigrationId<AddTranslationProposals>());
        DateTimeOffset savedBetween = UpdatedAt.AddHours(1);
        await _dbContext.Database.ExecuteSqlAsync($"""
            UPDATE translation."Translations"
            SET "TranslatedText" = 'Zapisane w przerwie', "Status" = 'Draft', "SubmittedById" = {SubmitterId},
                "UpdatedAt" = {savedBetween}
            WHERE "GossipId" = 1;
            """);

        // Act
        await _dbContext.Database.MigrateAsync();

        // Assert
        StoredRow row = (await ReadRowsAsync())[1];
        row.ProposalStampAt.ShouldBe(savedBetween);
        row.WaitingProposalId.ShouldBe((await ReadProposalsAsync()).ShouldHaveSingleItem().Id);
    }

    [Fact]
    public async Task Migrate_ARowThePreviousRevisionSavesWhileTheBackfillRuns_ShouldStayOutOfStep()
    {
        // Arrange: the previous revision holds the row while the backfill's one statement has already read its
        // snapshot. The stamp must come from that snapshot, never from the row it then waits for (spec 0014).
        await PlantAsync(1, "Szkic", "Draft");
        await _dbContext.Database.MigrateAsync(MigrationId<AddTranslationProposals>());
        DateTimeOffset savedDuring = UpdatedAt.AddHours(1);

        await using NpgsqlConnection previousRevision = new(_dbContext.Database.GetConnectionString());
        await previousRevision.OpenAsync();
        await using NpgsqlTransaction save = await previousRevision.BeginTransactionAsync();
        await using (NpgsqlCommand update = new(
            """
            UPDATE translation."Translations"
            SET "TranslatedText" = 'Zapisane w trakcie', "UpdatedAt" = @savedDuring
            WHERE "GossipId" = 1
            """,
            previousRevision,
            save))
        {
            update.Parameters.AddWithValue("savedDuring", savedDuring);
            await update.ExecuteNonQueryAsync();
        }

        // Act: the backfill waits on the row lock until the save lands.
        Task backfill = _dbContext.Database.MigrateAsync(MigrationId<BackfillTranslationProposals>());
        await WaitUntilStatementsWaitForALockAsync(1);
        await save.CommitAsync();
        await backfill;
        await _dbContext.Database.MigrateAsync();

        // Assert
        StoredRow row = (await ReadRowsAsync())[1];
        row.TranslatedText.ShouldBe("Zapisane w trakcie");
        row.UpdatedAt.ShouldBe(savedDuring);
        row.ProposalStampAt.ShouldBe(UpdatedAt);
        (await ReadProposalsAsync()).ShouldHaveSingleItem().Text.ShouldBe("Szkic");
    }

    [Fact]
    public async Task Migrate_ASaveThatWaitsForARowTheBackfillHolds_ShouldFinishWithoutADeadlock()
    {
        // Arrange: the backfill holds row 1 and waits for row 2, which a save of the previous revision holds;
        // then another save waits for row 1. A table lock the backfill took after its row locks would close
        // a cycle, and PostgreSQL would stop one of them with 40P01.
        await PlantAsync(1, "Pierwszy", "Draft");
        await PlantAsync(2, "Drugi", "Draft");
        await _dbContext.Database.MigrateAsync(MigrationId<AddTranslationProposals>());
        string connectionString = _dbContext.Database.GetConnectionString()!;

        await using NpgsqlConnection firstWriter = new(connectionString);
        await firstWriter.OpenAsync();
        await using NpgsqlTransaction firstSave = await firstWriter.BeginTransactionAsync();
        await using (NpgsqlCommand holdRowTwo = new(
            """UPDATE translation."Translations" SET "UpdatedAt" = now() WHERE "GossipId" = 2""",
            firstWriter,
            firstSave))
        {
            await holdRowTwo.ExecuteNonQueryAsync();
        }

        Task backfill = _dbContext.Database.MigrateAsync(MigrationId<BackfillTranslationProposals>());
        await WaitUntilStatementsWaitForALockAsync(1);

        await using NpgsqlConnection secondWriter = new(connectionString);
        await secondWriter.OpenAsync();
        await using NpgsqlCommand saveRowOne = new(
            """UPDATE translation."Translations" SET "TranslatedText" = 'Późny zapis', "UpdatedAt" = now() WHERE "GossipId" = 1""",
            secondWriter);
        Task<int> secondSave = saveRowOne.ExecuteNonQueryAsync();
        await WaitUntilStatementsWaitForALockAsync(2);

        // Act
        await firstSave.CommitAsync();
        await backfill;
        int saved = await secondSave;

        // Assert
        saved.ShouldBe(1);
        (await ReadRowsAsync())[1].TranslatedText.ShouldBe("Późny zapis");
    }

    [Fact]
    public async Task Migrate_AWriterThatReadTheTableBeforeTheFirstMigration_ShouldFinishWithoutADeadlock()
    {
        // Arrange: a transaction of the previous revision read the table (the import loads a chunk before it
        // writes it), the first migration then asks for its table locks, and then that transaction writes. A
        // weaker table lock the migration took before ACCESS EXCLUSIVE would close a cycle, and PostgreSQL
        // would stop one of them with 40P01.
        await PlantAsync(1, "Pierwszy", "Draft");

        await using NpgsqlConnection previousRevision = new(_dbContext.Database.GetConnectionString());
        await previousRevision.OpenAsync();
        await using NpgsqlTransaction import = await previousRevision.BeginTransactionAsync();
        await using (NpgsqlCommand readChunk = new(
            """SELECT count(*) FROM translation."Translations" """,
            previousRevision,
            import))
        {
            await readChunk.ExecuteScalarAsync();
        }

        Task addTables = _dbContext.Database.MigrateAsync(MigrationId<AddTranslationProposals>());
        await WaitUntilStatementsWaitForALockAsync(1);

        await using NpgsqlCommand writeChunk = new(
            """UPDATE translation."Translations" SET "TranslatedText" = 'Zapis importu' WHERE "GossipId" = 1""",
            previousRevision,
            import);

        // Act
        int written = await writeChunk.ExecuteNonQueryAsync();
        await import.CommitAsync();
        await addTables;

        // Assert
        written.ShouldBe(1);
        (await ReadRowsAsync())[1].TranslatedText.ShouldBe("Zapis importu");
    }

    [Fact]
    public async Task Migrate_ShouldLeaveBothPointerKeysValidatedAndIndexed()
    {
        // Arrange
        await PlantAsync(1, "Szkic", "Draft");

        // Act
        await _dbContext.Database.MigrateAsync();

        // Assert
        List<bool> validated = await _dbContext.Database.SqlQuery<bool>($"""
            SELECT convalidated AS "Value" FROM pg_constraint
            WHERE conname IN ('FK_Translations_TranslationProposals_LiveProposalId',
                              'FK_Translations_TranslationProposals_WaitingProposalId')
            """).ToListAsync();
        validated.ShouldBe([true, true]);

        List<string> indexes = await _dbContext.Database.SqlQuery<string>($"""
            SELECT indexname AS "Value" FROM pg_indexes
            WHERE indexname IN ('IX_Translations_LiveProposalId', 'IX_Translations_WaitingProposalId')
            ORDER BY indexname
            """).ToListAsync();
        indexes.ShouldBe(["IX_Translations_LiveProposalId", "IX_Translations_WaitingProposalId"]);
    }

    [Theory]
    [InlineData("missing author")]
    [InlineData("missing approver")]
    [InlineData("whitespace only")]
    [InlineData("another status")]
    public async Task Migrate_WhenARowCannotBecomeAProposal_ShouldStopRatherThanInventIt(string defect)
    {
        // Arrange: a proposal needs an author, an approved one a decider, and a text that is not blank.
        switch (defect)
        {
            case "missing author":
                await PlantAsync(1, "Bez autora", "Draft", withoutAuthor: true);
                break;
            case "missing approver":
                await PlantAsync(1, "Bez zatwierdzającego", "Approved", approverId: null);
                break;
            case "whitespace only":
                await PlantAsync(1, "  \n", "Draft");
                break;
            case "another status":
                await PlantAsync(1, "Polski bez statusu", "Untranslated");
                break;
        }

        // Act
        PostgresException refused = await Should.ThrowAsync<PostgresException>(() => _dbContext.Database.MigrateAsync());

        // Assert
        refused.MessageText.ShouldContain("Proposal backfill (#1384) stopped");
        (await _dbContext.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM translation."TranslationProposals"
            """).SingleAsync()).ShouldBe(0);
    }

    public TranslationProposalBackfillMigrationTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static string MigrationId<TMigration>()
        where TMigration : Migration
        => typeof(TMigration).GetCustomAttribute<MigrationAttribute>()!.Id;

    private async Task<string> ExecuteOnSharedDatabaseAsync(string sql)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext sharedDbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        await sharedDbContext.Database.ExecuteSqlRawAsync(sql);
        return sharedDbContext.Database.GetConnectionString()!;
    }

    private Task PlantAsync(
        long gossipId,
        string? polish,
        string status,
        Guid? approverId = null,
        bool removed = false,
        bool withoutAuthor = false)
    {
        Guid? author = polish is null || withoutAuthor ? null : SubmitterId;
        Guid? removedIn = removed ? VersionId : null;

        return _dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO translation."Translations"
                ("Id", "FileId", "GossipId", "SourceText", "TranslatedText", "Status", "SubmittedById",
                 "ApprovedById", "IntroducedInVersion", "RemovedInVersion", "CreatedAt", "UpdatedAt")
            VALUES ({Guid.CreateVersion7()}, {FileId}, {gossipId}, 'Show all', CAST({polish} AS text), {status},
                    CAST({author} AS uuid), CAST({approverId} AS uuid), {VersionId}, CAST({removedIn} AS uuid),
                    {CreatedAt}, {UpdatedAt});
            """);
    }

    private async Task WaitUntilStatementsWaitForALockAsync(int waiting)
    {
        await using NpgsqlConnection observer = new(_dbContext.Database.GetConnectionString());
        await observer.OpenAsync();
        await using NpgsqlCommand count = new(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
            """,
            observer);

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while ((long)(await count.ExecuteScalarAsync())! < waiting)
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException($"{waiting} statement(s) never waited for a row lock.");
            }

            await Task.Delay(20);
        }
    }

    private async Task<Dictionary<long, StoredRow>> ReadRowsAsync()
    {
        List<StoredRow> rows = await _dbContext.Database.SqlQuery<StoredRow>($"""
            SELECT "Id", "GossipId", "TranslatedText", "Status", "UpdatedAt", "WaitingProposalId", "LiveProposalId",
                   "ProposalStampAt", "ProposalStampNeedsReview"
            FROM translation."Translations"
            """).ToListAsync();

        return rows.ToDictionary(row => row.GossipId);
    }

    private Task<List<StoredProposal>> ReadProposalsAsync()
        => _dbContext.Database.SqlQuery<StoredProposal>($"""
            SELECT "Id", "TranslationId", "Text", "AuthorId", "CreatedAt", "WrittenAt", "Origin", "CopiedFromProposalId",
                   "Outcome", "DecidedById", "DecidedAt"
            FROM translation."TranslationProposals"
            """).ToListAsync();

    private sealed record StoredRow(
        Guid Id,
        long GossipId,
        string? TranslatedText,
        string Status,
        DateTimeOffset UpdatedAt,
        Guid? WaitingProposalId,
        Guid? LiveProposalId,
        DateTimeOffset? ProposalStampAt,
        bool? ProposalStampNeedsReview);

    private sealed record StoredProposal(
        Guid Id,
        Guid TranslationId,
        string Text,
        Guid AuthorId,
        DateTimeOffset CreatedAt,
        DateTimeOffset WrittenAt,
        string Origin,
        Guid? CopiedFromProposalId,
        string Outcome,
        Guid? DecidedById,
        DateTimeOffset? DecidedAt);
}
