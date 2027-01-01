using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.Translators;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translators;

[Collection("TranslationApi")]
public sealed class ExportMyContributionDataTests : IAsyncLifetime
{
    private const string ExportPath = "/api/v1/translators/me/data-export";
    private const int FileId = 620756992;
    private const string CallerDisplayName = "Frodo Baggins";
    private const string CallerEmail = "frodo@shire.me";
    private static readonly DateTimeOffset Now = new(2026, 7, 12, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private readonly Dictionary<TranslationId, Func<ApplicationWriteDbContext, Translation, Task>> _seedSteps = [];
    private GameVersionId _versionId;
    private Guid _callerIdentity;
    private TranslatorId _callerId;
    private TranslatorId _otherId;

    public ExportMyContributionDataTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\", translation.\"GlossaryEntries\" CASCADE;");

        _callerIdentity = Guid.NewGuid();

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator caller = Translator.Create(
            IdentityId.FromValue(_callerIdentity),
            DisplayName.Create(CallerDisplayName).Value,
            Email.Create(CallerEmail).Value,
            Now).Value;
        Translator other = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Samwise Gamgee").Value, email: null, Now).Value;
        dbContext.Translators.AddRange(caller, other);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _callerId = caller.Id;
        _otherId = other.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Export_WithoutToken_ShouldReturn401()
    {
        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(ExportPath);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Export_WithNoContributions_ShouldReturnTheProfileWithAnEmptySummary()
    {
        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        export.Profile.ShouldNotBeNull();
        export.Profile.TranslatorId.ShouldBe(_callerId);
        export.Profile.IdentityId.Value.ShouldBe(_callerIdentity);
        export.Profile.DisplayName.ShouldBe(CallerDisplayName);
        export.Profile.Email.ShouldBe(CallerEmail);
        export.Contributions.SubmittedTotal.ShouldBe(0);
        export.Contributions.ApprovedTotal.ShouldBe(0);
        export.Contributions.SubmittedRows.ShouldBeEmpty();
        export.Contributions.ApprovedRows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Export_ShouldSummarizeAndListOnlyTheCallersAttribution()
    {
        // Arrange: rows 1001-1003 involve the caller; 1004 and 1005 belong to the other translator.
        await SeedAsync(
            SubmittedRow(1001, _callerId),
            ApprovedRow(1002, submittedBy: _callerId, approvedBy: _otherId),
            ApprovedRow(1003, submittedBy: _otherId, approvedBy: _callerId),
            SubmittedRow(1004, _otherId),
            ApprovedRow(1005, submittedBy: _otherId, approvedBy: _otherId));

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        export.Contributions.SubmittedTotal.ShouldBe(2);
        export.Contributions.SubmittedDraft.ShouldBe(1);
        export.Contributions.SubmittedApproved.ShouldBe(1);
        export.Contributions.SubmittedNeedsReview.ShouldBe(0);
        export.Contributions.ApprovedTotal.ShouldBe(1);
        export.Contributions.SubmittedRows.Select(row => row.GossipId).ShouldBe([1001L, 1002L]);
        export.Contributions.ApprovedRows.Select(row => row.GossipId).ShouldBe([1003L]);
        export.Contributions.SubmittedRows.ShouldAllBe(row => row.FileId == FileId);
    }

    [Fact]
    public async Task Export_ShouldListOnlyTheGlossaryChangesTheCallerMadeOldestFirst()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(
            GlossaryEntryText.Create("Shirriff", "Stróż", null, [], warnsWhenMissing: true).Value, _callerId, Now);
        GlossaryChange created = entry.NewChanges[^1];
        await InWriteContextAsync(dbContext => dbContext.GlossaryEntries.Add(entry));
        GlossaryChange changedByTheOther = null!;
        await InWriteContextAsync(dbContext =>
        {
            GlossaryEntry loaded = dbContext.GlossaryEntries.Single();
            loaded.Change(
                GlossaryEntryText.Create("Shirriff", "Szeryf", null, [], warnsWhenMissing: true).Value,
                _otherId, loaded.Version, Now.AddHours(1));
            changedByTheOther = loaded.NewChanges[^1];
        });
        GlossaryChange removed = null!;
        await InWriteContextAsync(dbContext =>
        {
            GlossaryEntry loaded = dbContext.GlossaryEntries.Single();
            loaded.Remove(_callerId, Now.AddHours(2));
            removed = loaded.NewChanges[^1];
        });

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        export.Contributions.GlossaryChanges.ShouldBe(
        [
            new ContributionGlossaryChangeDto(created.Id, entry.Id, GlossaryChangeKind.Created, Now),
            new ContributionGlossaryChangeDto(removed.Id, entry.Id, GlossaryChangeKind.Removed, Now.AddHours(2)),
        ]);
        export.Contributions.GlossaryChanges.ShouldNotContain(change => change.ChangeId == changedByTheOther.Id);
    }

    [Fact]
    public async Task Export_ShouldListOnlyTheCatalogImportsTheCallerMadeOldestFirst()
    {
        // Arrange
        CompanionDataset later = Import(_callerId, Now.AddDays(1));
        CompanionDataset earlier = Import(_callerId, Now);
        await InWriteContextAsync(dbContext =>
            dbContext.CompanionDatasets.AddRange(later, Import(_otherId, Now.AddHours(1)), earlier));

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        export.Contributions.CatalogImports.ShouldBe(
        [
            new ContributionCatalogImportDto(earlier.Id, Now),
            new ContributionCatalogImportDto(later.Id, Now.AddDays(1))
        ]);

        static CompanionDataset Import(TranslatorId importedById, DateTimeOffset importedAt) =>
            CompanionDataset.Create(
                CompanionDatasetLabel.Create("Update 50.4").Value,
                [CompanionKindCounts.Create(CatalogKind.Quest, entries: 1, slots: 1, matchedSlots: 0)],
                importedById,
                importedAt).Value;
    }

    [Fact]
    public async Task Export_ShouldListTheProposalsTheCallerWroteAndDecidedWithTheirExactTimes()
    {
        // Arrange: proposals record each person's own act, so their times are exact (ADR-0032 amendment).
        await SeedAsync(
            SubmittedRow(1001, _callerId),
            ApprovedRow(1002, submittedBy: _otherId, approvedBy: _callerId));

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        ContributionProposalDto written = export.Contributions.Proposals.ShouldHaveSingleItem();
        written.GossipId.ShouldBe(1001L);
        written.Origin.ShouldBe(TranslationProposalOrigin.Save);
        written.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        written.WrittenAt.ShouldBe(Now);
        written.DecidedAt.ShouldBeNull();
        ContributionProposalDto decided = export.Contributions.DecidedProposals.ShouldHaveSingleItem();
        decided.GossipId.ShouldBe(1002L);
        decided.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
        decided.DecidedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task Export_ShouldCarryTheReasonOfEverySendBackTheCallerGotOrMade()
    {
        // Arrange
        await SeedAsync(
            SentBackRow(1001, submittedBy: _callerId, sentBackBy: _otherId, "Do poprawy: termin"),
            SentBackRow(1002, submittedBy: _otherId, sentBackBy: _callerId, "Literówka"));

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        ContributionProposalDto written = export.Contributions.Proposals.ShouldHaveSingleItem();
        (written.GossipId, written.Outcome, written.RejectionReason).ShouldBe(
            (1001L, TranslationProposalOutcome.Rejected, "Do poprawy: termin"));
        ContributionProposalDto decided = export.Contributions.DecidedProposals.ShouldHaveSingleItem();
        (decided.GossipId, decided.DecidedAt, decided.RejectionReason).ShouldBe(
            (1002L, (DateTimeOffset?)Now.AddHours(1), "Literówka"));
        export.Contributions.SubmittedRows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Export_ABackfillProposal_ShouldCarryNoTime()
    {
        // Arrange: a backfill proposal's time is the row's last change, not the person's act.
        Translation row = SubmittedRow(1001, _callerId);
        await SeedAsync(row);
        await _factory.ExecuteSqlAsync(
            $"UPDATE translation.\"TranslationProposals\" SET \"Origin\" = 'Backfill' WHERE \"TranslationId\" = '{row.Id.Value}';");

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        ContributionProposalDto backfilled = export.Contributions.Proposals.ShouldHaveSingleItem();
        backfilled.Origin.ShouldBe(TranslationProposalOrigin.Backfill);
        backfilled.WrittenAt.ShouldBeNull();
        backfilled.DecidedAt.ShouldBeNull();
    }

    [Fact]
    public async Task Export_AnApprovedAgainCopy_ShouldCarryTheTimeItsTextWasWrittenNotTheApproval()
    {
        // Arrange: an approval again copies the caller's text later, as another person's act.
        Translation row = SubmittedRow(1001, _callerId);
        await SeedAsync(row);
        DateTimeOffset approvedAgainAt = Now.AddDays(1);
        await _factory.ExecuteSqlAsync(
            $"UPDATE translation.\"TranslationProposals\" SET \"Origin\" = 'ApprovedAgain', \"CreatedAt\" = '{approvedAgainAt:O}' WHERE \"TranslationId\" = '{row.Id.Value}';");

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        ContributionProposalDto copy = export.Contributions.Proposals.ShouldHaveSingleItem();
        copy.Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        copy.WrittenAt.ShouldBe(Now);
    }

    [Fact]
    public async Task Export_AnApprovedAgainCopyOfABackfillProposal_ShouldCarryNoWrittenTimeButItsDecidedTime()
    {
        // Arrange: the copy keeps the backfill's written time, which is the row's last change, not an act.
        Translation row = SubmittedRow(1001, _callerId);
        await SeedAsync(row);
        DateTimeOffset approvedAgainAt = Now.AddDays(1);
        await _factory.ExecuteSqlAsync(
            $"UPDATE translation.\"TranslationProposals\" SET \"Origin\" = 'Backfill' WHERE \"TranslationId\" = '{row.Id.Value}';");
        await _factory.ExecuteSqlAsync(
            $"INSERT INTO translation.\"TranslationProposals\" (\"Id\", \"TranslationId\", \"Text\", \"AuthorId\", \"CreatedAt\", \"WrittenAt\", \"Origin\", \"CopiedFromProposalId\", \"Outcome\", \"DecidedById\", \"DecidedAt\") " +
            $"SELECT '{Guid.CreateVersion7()}', \"TranslationId\", \"Text\", \"AuthorId\", '{approvedAgainAt:O}', \"WrittenAt\", 'ApprovedAgain', \"Id\", 'Approved', \"AuthorId\", '{approvedAgainAt:O}' " +
            $"FROM translation.\"TranslationProposals\" WHERE \"TranslationId\" = '{row.Id.Value}';");

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        ContributionProposalDto copy = export.Contributions.Proposals
            .Single(proposal => proposal.Origin == TranslationProposalOrigin.ApprovedAgain);
        copy.WrittenAt.ShouldBeNull();
        copy.DecidedAt.ShouldBe(approvedAgainAt);
    }

    [Fact]
    public async Task Export_ShouldKeepTheRowsTheCallerApprovedBeforeTheProposalsExisted()
    {
        // Arrange: a backfilled Draft keeps its old approver on the row, with no approved proposal behind it,
        // so the approver list still reads the row (ADR-0032).
        Translation row = SubmittedRow(1001, _otherId);
        await SeedAsync(row);
        await _factory.ExecuteSqlAsync(
            $"UPDATE translation.\"Translations\" SET \"ApprovedById\" = '{_callerId.Value}' WHERE \"Id\" = '{row.Id.Value}';");

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        export.Contributions.ApprovedRows.ShouldHaveSingleItem().GossipId.ShouldBe(1001L);
        export.Contributions.DecidedProposals.ShouldBeEmpty();
    }

    [Fact]
    public async Task Export_ShouldCountAnInvalidatedSubmissionAsNeedsReview()
    {
        // Arrange: a game update reworded the source under the caller's translation.
        Translation invalidated = SubmittedRow(1001, _callerId);
        AddSeedStep(invalidated, (_, seeded) =>
        {
            seeded.ApplySourceChange(TranslationSource.Create("Reworded source", null, null).Value, _versionId, Now);
            return Task.CompletedTask;
        });
        await SeedAsync(invalidated);

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        export.Contributions.SubmittedTotal.ShouldBe(1);
        export.Contributions.SubmittedNeedsReview.ShouldBe(1);
        export.Contributions.SubmittedRows.Single().Status.ShouldBe(TranslationStatus.NeedsReview);
    }

    [Fact]
    public async Task Export_ShouldIncludeSoftRemovedRows()
    {
        // Arrange: the credit stays personal data after the row left the game (ADR-0032).
        Translation removed = SubmittedRow(1001, _callerId);
        AddSeedStep(removed, (_, seeded) =>
        {
            seeded.MarkRemoved(_versionId, Now);
            return Task.CompletedTask;
        });
        await SeedAsync(removed);

        // Act
        TranslatorDataExportResponse export = await ExportAsync();

        // Assert
        export.Contributions.SubmittedTotal.ShouldBe(1);
        export.Contributions.SubmittedRows.Single().GossipId.ShouldBe(1001L);
    }

    private async Task InWriteContextAsync(Action<ApplicationWriteDbContext> work)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        work(dbContext);
        await dbContext.SaveChangesAsync();
    }

    private async Task<TranslatorDataExportResponse> ExportAsync()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TranslationSystemApiFactory.CreateAccessToken(
                AuthConstants.Roles.Translator,
                subject: _callerIdentity,
                displayName: CallerDisplayName,
                email: CallerEmail));

        HttpResponseMessage response = await client.GetAsync(ExportPath);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<TranslatorDataExportResponse>(JsonOptions))!;
    }

    private async Task SeedAsync(params Translation[] rows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        dbContext.Translations.AddRange(rows);
        await dbContext.SaveChangesAsync();
        await RunSeedStepsAsync(dbContext, rows);
    }

    private Translation SubmittedRow(int gossipId, TranslatorId submittedBy)
    {
        Translation row = CreateUntranslatedRow(gossipId);
        AddSeedStep(row, async (dbContext, seeded) => await dbContext.SeedProposalAsync(seeded, "Polski tekst", submittedBy, Now));
        return row;
    }

    private Translation ApprovedRow(int gossipId, TranslatorId submittedBy, TranslatorId approvedBy)
    {
        Translation row = CreateUntranslatedRow(gossipId);
        AddSeedStep(row, async (dbContext, seeded) =>
            await dbContext.SeedApprovedTextAsync(seeded, "Polski tekst", submittedBy, approvedBy, Now));
        return row;
    }

    private Translation SentBackRow(int gossipId, TranslatorId submittedBy, TranslatorId sentBackBy, string reason)
    {
        Translation row = SubmittedRow(gossipId, submittedBy);
        AddSeedStep(row, async (dbContext, seeded) =>
            await dbContext.SeedRejectionAsync(seeded, reason, sentBackBy, Now.AddHours(1)));
        return row;
    }

    private Translation CreateUntranslatedRow(int gossipId)
        => Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("Source text", null, null).Value,
            _versionId,
            Now).Value;

    /// <summary>Queues a proposal step for <see cref="SeedAsync"/>, after any step the row already has.</summary>
    private void AddSeedStep(Translation row, Func<ApplicationWriteDbContext, Translation, Task> step)
    {
        if (_seedSteps.Remove(row.Id, out Func<ApplicationWriteDbContext, Translation, Task>? earlier))
        {
            _seedSteps[row.Id] = async (dbContext, seeded) =>
            {
                await earlier(dbContext, seeded);
                await step(dbContext, seeded);
            };
            return;
        }

        _seedSteps[row.Id] = step;
    }

    /// <summary>
    /// Runs each row's queued steps after the rows are saved: a new row and its first proposal point at each
    /// other, so EF cannot insert both in one save.
    /// </summary>
    private async Task RunSeedStepsAsync(ApplicationWriteDbContext dbContext, IEnumerable<Translation> rows)
    {
        foreach (Translation row in rows)
        {
            if (_seedSteps.Remove(row.Id, out Func<ApplicationWriteDbContext, Translation, Task>? steps))
            {
                await steps(dbContext, row);
                await dbContext.SaveChangesAsync();
            }
        }
    }
}
