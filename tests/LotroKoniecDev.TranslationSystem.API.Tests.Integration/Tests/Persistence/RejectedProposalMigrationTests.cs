using System.Reflection;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// The three migrations of #1345, run through the context the prod migrator builds, over rows as the previous
/// release stores them. In the lock tests the writer gives up after half a second and the migrator waits for 30
/// before PostgreSQL looks for a deadlock. So a cycle always fails the writer, and EF's retry cannot hide it.
/// </summary>
[Collection("TranslationApi")]
public sealed class RejectedProposalMigrationTests : IAsyncLifetime
{
    private const string DatabaseName = "rejected_proposal_migration";
    private const string CheckViolation = "23514";
    private const string ForeignKeyViolation = "23503";
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid VersionId = Guid.CreateVersion7();
    private static readonly Guid AuthorId = Guid.CreateVersion7();
    private static readonly Guid ReviewerId = Guid.CreateVersion7();
    private static readonly Guid RowId = Guid.CreateVersion7();
    private static readonly Guid WaitingId = Guid.CreateVersion7();

    private readonly TranslationSystemApiFactory _factory;
    private MigrationDatabase _database = null!;
    private ApplicationWriteDbContext _dbContext = null!;

    public async Task InitializeAsync()
    {
        _database = await MigrationDatabase.CreateAsync(_factory, DatabaseName, "-c deadlock_timeout=30s");
        _dbContext = _database.DbContext;
        await _dbContext.Database.MigrateAsync(MigrationId<CleanUpTranslationsSooner>());

        await _dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO translation."GameVersions" ("Id", "LotroNotationVersion", "Status", "DetectedAt")
            VALUES ({VersionId}, '48.0', 'Processed', {CreatedAt});
            INSERT INTO translation."Translators" ("Id", "IdentityId", "DisplayName", "Email", "ProvisionedAt")
            VALUES ({AuthorId}, {Guid.CreateVersion7()}, 'Author', NULL, {CreatedAt}),
                   ({ReviewerId}, {Guid.CreateVersion7()}, 'Reviewer', NULL, {CreatedAt});
            INSERT INTO translation."Translations"
                ("Id", "FileId", "GossipId", "SourceText", "TranslatedText", "Status", "SubmittedById",
                 "IntroducedInVersion", "CreatedAt", "UpdatedAt")
            VALUES ({RowId}, 620756992, 1, 'High Elf', 'Wysoki elf', 'Draft', {AuthorId}, {VersionId}, {CreatedAt}, {CreatedAt});
            INSERT INTO translation."TranslationProposals"
                ("Id", "TranslationId", "Text", "AuthorId", "CreatedAt", "WrittenAt", "Origin", "Outcome")
            VALUES ({WaitingId}, {RowId}, 'Wysoki elf', {AuthorId}, {CreatedAt}, {CreatedAt}, 'Save', 'Waiting');
            UPDATE translation."Translations" SET "WaitingProposalId" = {WaitingId} WHERE "Id" = {RowId};
            """);
    }

    public Task DisposeAsync()
        => _database.DisposeAsync().AsTask();

    [Fact]
    public async Task Migrate_ShouldKeepEveryRowOfThePreviousReleaseWithNoSentBackText()
    {
        // Act
        await _dbContext.Database.MigrateAsync();

        // Assert
        StoredPointers row = await _dbContext.Database.SqlQuery<StoredPointers>($"""
            SELECT translation."WaitingProposalId", translation."RejectedProposalId", proposal."RejectionReason"
            FROM translation."Translations" AS translation
            JOIN translation."TranslationProposals" AS proposal ON proposal."Id" = translation."WaitingProposalId"
            """).SingleAsync();
        row.ShouldBe(new StoredPointers(WaitingId, null, null));
    }

    [Fact]
    public async Task Migrate_ShouldLeaveThePointerKeyValidatedAndIndexed()
    {
        // Act
        await _dbContext.Database.MigrateAsync();

        // Assert
        bool validated = await _dbContext.Database.SqlQuery<bool>($"""
            SELECT convalidated AS "Value" FROM pg_constraint
            WHERE conname = 'FK_Translations_TranslationProposals_RejectedProposalId'
            """).SingleAsync();
        validated.ShouldBeTrue();

        string index = await _dbContext.Database.SqlQuery<string>($"""
            SELECT indexdef AS "Value" FROM pg_indexes WHERE indexname = 'IX_Translations_RejectedProposalId'
            """).SingleAsync();
        index.ShouldEndWith("""WHERE ("RejectedProposalId" IS NOT NULL)""");
    }

    [Theory]
    [InlineData("Rejected", null)]
    [InlineData("Approved", "Ustalony termin to „Elf wysokiego rodu”.")]
    public async Task Migrate_ShouldRefuseAnOutcomeThatDoesNotFitItsReason(string outcome, string? reason)
    {
        // Arrange
        await _dbContext.Database.MigrateAsync();

        // Act
        PostgresException refused = await Should.ThrowAsync<PostgresException>(() => _dbContext.Database.ExecuteSqlAsync($"""
            UPDATE translation."TranslationProposals"
            SET "Outcome" = {outcome}, "RejectionReason" = CAST({reason} AS text), "DecidedById" = {ReviewerId},
                "DecidedAt" = {CreatedAt}
            WHERE "Id" = {WaitingId}
            """));

        // Assert
        refused.SqlState.ShouldBe(CheckViolation);
        refused.ConstraintName.ShouldBe("CK_TranslationProposals_RejectionReason");
    }

    [Fact]
    public async Task Migrate_ShouldRefuseAPointerToNoProposal()
    {
        // Arrange
        await _dbContext.Database.MigrateAsync();

        // Act
        PostgresException refused = await Should.ThrowAsync<PostgresException>(() => _dbContext.Database.ExecuteSqlAsync($"""
            UPDATE translation."Translations" SET "RejectedProposalId" = {Guid.CreateVersion7()} WHERE "Id" = {RowId}
            """));

        // Assert
        refused.SqlState.ShouldBe(ForeignKeyViolation);
    }

    [Fact]
    public async Task Migrate_AReadOfTheRowsThatGoesOnToTheProposals_ShouldNotDeadlockWithTheFirstMigration()
    {
        // Arrange
        await using RunningRelease running = await RunningRelease.BeginAsync(_dbContext);
        await running.ExecuteAsync("""SELECT count(*) FROM translation."Translations" """);

        Task migration = _dbContext.Database.MigrateAsync(MigrationId<AddRejectedProposalPointer>());
        await WaitUntilAStatementWaitsForALockAsync();

        // Act
        await running.ExecuteAsync("""SELECT count(*) FROM translation."TranslationProposals" """);
        await running.CommitAsync();
        await migration;

        // Assert
        (await ReadAppliedMigrationAsync()).ShouldBe(MigrationId<AddRejectedProposalPointer>());
    }

    [Fact]
    public async Task Migrate_AWriteOfAProposalThatGoesOnToItsRow_ShouldNotDeadlockWithTheSecondMigration()
    {
        // Arrange
        await _dbContext.Database.MigrateAsync(MigrationId<AddRejectedProposalPointer>());
        await using RunningRelease running = await RunningRelease.BeginAsync(_dbContext);
        await running.ExecuteAsync("""UPDATE translation."TranslationProposals" SET "Text" = 'Elf' """);

        Task migration = _dbContext.Database.MigrateAsync(MigrationId<AddProposalRejectionReason>());
        await WaitUntilAStatementWaitsForALockAsync();

        // Act
        await running.ExecuteAsync("""UPDATE translation."Translations" SET "TranslatedText" = 'Elf' """);
        await running.CommitAsync();
        await migration;

        // Assert
        (await ReadAppliedMigrationAsync()).ShouldBe(MigrationId<AddProposalRejectionReason>());
    }

    [Fact]
    public async Task Migrate_AWriteOfAProposalThatGoesOnToItsRow_ShouldNotDeadlockWithTheKeyMigration()
    {
        // Arrange
        await _dbContext.Database.MigrateAsync(MigrationId<AddProposalRejectionReason>());
        await using RunningRelease running = await RunningRelease.BeginAsync(_dbContext);
        await running.ExecuteAsync("""UPDATE translation."TranslationProposals" SET "Text" = 'Elf' """);

        Task migration = _dbContext.Database.MigrateAsync(MigrationId<AddRejectedProposalPointerKey>());
        await WaitUntilAStatementWaitsForALockAsync();

        // Act
        await running.ExecuteAsync("""UPDATE translation."Translations" SET "TranslatedText" = 'Elf' """);
        await running.CommitAsync();
        await migration;

        // Assert
        (await ReadAppliedMigrationAsync()).ShouldBe(MigrationId<AddRejectedProposalPointerKey>());
    }

    public RejectedProposalMigrationTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static string MigrationId<TMigration>()
        where TMigration : Migration
        => typeof(TMigration).GetCustomAttribute<MigrationAttribute>()!.Id;

    private async Task<string> ReadAppliedMigrationAsync() =>
        (await _dbContext.Database.GetAppliedMigrationsAsync()).Last();

    private async Task WaitUntilAStatementWaitsForALockAsync()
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
        while ((long)(await count.ExecuteScalarAsync())! is 0)
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException("The migration never waited for a lock.");
            }

            await Task.Delay(20);
        }
    }

    private sealed record StoredPointers(Guid? WaitingProposalId, Guid? RejectedProposalId, string? RejectionReason);

    /// <summary>
    /// One transaction of the release that runs during the deploy. It writes with UPDATE: an INSERT of a proposal
    /// locks its row too, and that hides a cycle.
    /// </summary>
    private sealed class RunningRelease : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;

        public async Task ExecuteAsync(string sql)
        {
            await using NpgsqlCommand command = new(sql, _connection, _transaction);
            await command.ExecuteNonQueryAsync();
        }

        public Task CommitAsync() => _transaction.CommitAsync();

        public async ValueTask DisposeAsync()
        {
            await _transaction.DisposeAsync();
            await _connection.DisposeAsync();
        }

        public static async Task<RunningRelease> BeginAsync(ApplicationWriteDbContext dbContext)
        {
            NpgsqlConnection connection = new(new NpgsqlConnectionStringBuilder(dbContext.Database.GetConnectionString())
            {
                Options = "-c lock_timeout=500ms",
                Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();

            return new RunningRelease(connection, await connection.BeginTransactionAsync());
        }

        private RunningRelease(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
        }
    }
}
