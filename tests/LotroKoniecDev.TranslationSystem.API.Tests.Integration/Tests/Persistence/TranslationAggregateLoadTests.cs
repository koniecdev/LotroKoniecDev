using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// A proposal is part of its row (ADR-0078): every load brings the row with its waiting and its live
/// proposal, and EF inserts a proposal that only the row holds.
/// </summary>
[Collection("TranslationApi")]
public sealed class TranslationAggregateLoadTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;
    private TranslatorId _reviewerId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        Translator reviewer = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Reviewer").Value, email: null, Now).Value;
        dbContext.Translators.AddRange(seeder, reviewer);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _seederId = seeder.Id;
        _reviewerId = reviewer.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task GetByIdAsync_RowWithAWaitingAndALiveProposal_ShouldLoadBoth()
    {
        // Arrange
        (Translation seeded, TranslationProposal live, TranslationProposal waiting) = await SeedApprovedRowWithAWaitingProposalAsync(1);
        using IServiceScope scope = _factory.Services.CreateScope();
        ITranslationRepository repository = scope.ServiceProvider.GetRequiredService<ITranslationRepository>();

        // Act
        Maybe<Translation> loaded = await repository.GetByIdAsync(seeded.Id, CancellationToken.None);

        // Assert
        loaded.HasValue.ShouldBeTrue();
        loaded.Value.LiveProposal.ShouldNotBeNull().Id.ShouldBe(live.Id);
        loaded.Value.WaitingProposal.ShouldNotBeNull().Text.Value.ShouldBe(waiting.Text.Value);
    }

    [Fact]
    public async Task GetByIdsAsync_RowsWithProposals_ShouldLoadEveryRowsProposals()
    {
        // Arrange
        (Translation first, TranslationProposal firstLive, TranslationProposal firstWaiting) = await SeedApprovedRowWithAWaitingProposalAsync(3);
        (Translation second, TranslationProposal secondLive, TranslationProposal secondWaiting) = await SeedApprovedRowWithAWaitingProposalAsync(4);
        using IServiceScope scope = _factory.Services.CreateScope();
        ITranslationRepository repository = scope.ServiceProvider.GetRequiredService<ITranslationRepository>();

        // Act
        IReadOnlyList<Translation> loaded = await repository.GetByIdsAsync([first.Id, second.Id], CancellationToken.None);

        // Assert
        loaded.Count.ShouldBe(2);
        Translation loadedFirst = loaded.Single(row => row.Id == first.Id);
        loadedFirst.LiveProposal.ShouldNotBeNull().Id.ShouldBe(firstLive.Id);
        loadedFirst.WaitingProposal.ShouldNotBeNull().Id.ShouldBe(firstWaiting.Id);
        Translation loadedSecond = loaded.Single(row => row.Id == second.Id);
        loadedSecond.LiveProposal.ShouldNotBeNull().Id.ShouldBe(secondLive.Id);
        loadedSecond.WaitingProposal.ShouldNotBeNull().Id.ShouldBe(secondWaiting.Id);
    }

    [Fact]
    public async Task GetRowsToFillAsync_ShouldLoadTheRowsWithTheirProposals()
    {
        // Arrange: an empty row and a draft, whose waiting proposal the copy replaces (#1648).
        (Translation seeded, _, _) = await SeedApprovedRowWithAWaitingProposalAsync(8);
        await SeedRowAsync(9, polish: null);
        TranslationProposal waiting = (await SeedRowAsync(10, polish: "Szkic")).ShouldNotBeNull();
        using IServiceScope scope = _factory.Services.CreateScope();
        ITranslationRepository repository = scope.ServiceProvider.GetRequiredService<ITranslationRepository>();
        TranslationSource source = TranslationSource.Create("English", null, null).Value;

        // Act
        IReadOnlyList<Translation> loaded = await repository.GetRowsToFillAsync(
            source, seeded.Id, "Nowy tekst", CancellationToken.None);

        // Assert
        loaded.Select(row => row.FragmentKey.GossipId).ShouldBe([9, 10], ignoreOrder: true);
        loaded.Single(row => row.FragmentKey.GossipId == 9).WaitingProposal.ShouldBeNull();
        loaded.Single(row => row.FragmentKey.GossipId == 10).WaitingProposal.ShouldNotBeNull().Id.ShouldBe(waiting.Id);
    }

    [Fact]
    public async Task Query_RowWithProposalsAndNoInclude_ShouldLoadBoth()
    {
        // Arrange: the model includes both proposals in every query of the row, so a load added later cannot
        // return half an aggregate.
        (Translation seeded, TranslationProposal live, TranslationProposal waiting) = await SeedApprovedRowWithAWaitingProposalAsync(5);
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        // Act
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == seeded.Id);

        // Assert
        row.LiveProposal.ShouldNotBeNull().Id.ShouldBe(live.Id);
        row.WaitingProposal.ShouldNotBeNull().Id.ShouldBe(waiting.Id);
    }

    [Fact]
    public async Task SaveChanges_ASaveOnALoadedRow_ShouldInsertTheNewProposalAndMarkTheOldOneReplaced()
    {
        // Arrange: no code adds the proposal to a set; the row holds it.
        (Translation seeded, _, TranslationProposal waiting) = await SeedApprovedRowWithAWaitingProposalAsync(6);
        TranslationProposalId writtenId;
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            ITranslationRepository repository = scope.ServiceProvider.GetRequiredService<ITranslationRepository>();
            ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
            Translation row = (await repository.GetByIdAsync(seeded.Id, CancellationToken.None)).Value;

            // Act
            writtenId = row.Propose("Trzeci", _seederId, TranslationProposalOrigin.Save, null, Now.AddHours(3)).Value.Id;
            await dbContext.SaveChangesAsync();
        }

        // Assert
        List<TranslationProposal> stored = await ReadProposalsAsync(seeded.Id);
        stored.Single(proposal => proposal.Id == writtenId).Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        stored.Single(proposal => proposal.Id == waiting.Id).Outcome.ShouldBe(TranslationProposalOutcome.Replaced);
        (await ReadRowAsync(seeded.Id)).WaitingProposalId.ShouldBe(writtenId);
    }

    [Fact]
    public async Task SaveChanges_AnApprovalAgainOnALoadedRow_ShouldInsertTheCopyAsTheLiveProposal()
    {
        // Arrange: the copy is reached only through the row's live proposal.
        (Translation seeded, TranslationProposal live, _) = await SeedApprovedRowWithAWaitingProposalAsync(7);
        await ApplySourceChangeAsync(seeded.Id);
        TranslationProposalId copyId;
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            ITranslationRepository repository = scope.ServiceProvider.GetRequiredService<ITranslationRepository>();
            ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
            Translation row = (await repository.GetByIdAsync(seeded.Id, CancellationToken.None)).Value;

            // Act
            Result<TranslationApproval> approval = row.Approve(live.Id, row.UpdatedAt, _seederId, Now.AddHours(4));
            approval.IsSuccess.ShouldBeTrue();
            copyId = row.LiveProposal.ShouldNotBeNull().Id;
            await dbContext.SaveChangesAsync();
        }

        // Assert
        TranslationProposal copy = (await ReadProposalsAsync(seeded.Id)).Single(proposal => proposal.Id == copyId);
        copy.Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        copy.CopiedFromProposalId.ShouldBe(live.Id);
        (await ReadRowAsync(seeded.Id)).LiveProposalId.ShouldBe(copyId);
    }

    [Fact]
    public async Task SaveChanges_ASendBackAndThenASaveOnLoadedRows_ShouldStoreAndClearThePointer()
    {
        // Arrange: EF orders the proposal's statements and the row's two keys to it, in both directions.
        (Translation seeded, _, TranslationProposal waiting) = await SeedApprovedRowWithAWaitingProposalAsync(11);

        // Act
        await ChangeALoadedRowAsync(seeded.Id, row => row.Reject(
            waiting.Id, TranslationRejectionReason.Create("Termin").Value, _reviewerId, Now.AddHours(2)).IsSuccess);
        Translation sentBack = await ReadRowAsync(seeded.Id);
        await ChangeALoadedRowAsync(seeded.Id, row => row.Propose(
            "Trzeci", _seederId, TranslationProposalOrigin.Save, null, Now.AddHours(3)).IsSuccess);
        Translation savedAgain = await ReadRowAsync(seeded.Id);

        // Assert
        sentBack.RejectedProposalId.ShouldBe(waiting.Id);
        sentBack.WaitingProposalId.ShouldBeNull();
        savedAgain.RejectedProposalId.ShouldBeNull();
        savedAgain.WaitingProposal.ShouldNotBeNull().Text.Value.ShouldBe("Trzeci");
        TranslationProposal stored = (await ReadProposalsAsync(seeded.Id)).Single(proposal => proposal.Id == waiting.Id);
        stored.Outcome.ShouldBe(TranslationProposalOutcome.Rejected);
        stored.RejectionReason.ShouldNotBeNull().Value.ShouldBe("Termin");
    }

    public TranslationAggregateLoadTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<(Translation Row, TranslationProposal Live, TranslationProposal Waiting)> SeedApprovedRowWithAWaitingProposalAsync(int gossipId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;
        TranslationProposal live = await dbContext.SeedApprovedTextAsync(row, "Polski", _seederId, _seederId, Now);
        TranslationProposal waiting = await dbContext.SeedProposalAsync(row, "Poprawka", _seederId, Now.AddHours(1));
        return (row, live, waiting);
    }

    /// <returns>The waiting proposal, or null for a row with no Polish.</returns>
    private async Task<TranslationProposal?> SeedRowAsync(int gossipId, string? polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;
        dbContext.Translations.Add(row);
        await dbContext.SaveChangesAsync();
        return polish is null ? null : await dbContext.SeedProposalAsync(row, polish, _seederId, Now);
    }

    private async Task ApplySourceChangeAsync(TranslationId id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        row.ApplySourceChange(TranslationSource.Create("English reworded", null, null).Value, _versionId, Now.AddHours(2));
        await dbContext.SaveChangesAsync();
    }

    private async Task ChangeALoadedRowAsync(TranslationId id, Func<Translation, bool> change)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ITranslationRepository repository = scope.ServiceProvider.GetRequiredService<ITranslationRepository>();
        Translation row = (await repository.GetByIdAsync(id, CancellationToken.None)).Value;
        change(row).ShouldBeTrue();
        await scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>().SaveChangesAsync();
    }

    private async Task<List<TranslationProposal>> ReadProposalsAsync(TranslationId id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.TranslationProposals.AsNoTracking()
            .Where(proposal => proposal.TranslationId == id)
            .ToListAsync();
    }

    private async Task<Translation> ReadRowAsync(TranslationId id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations.AsNoTracking().SingleAsync(translation => translation.Id == id);
    }
}
