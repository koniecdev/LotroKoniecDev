using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Concurrency;

/// <summary>
/// Pins the guards against a commit in between: an approve built on an old copy loses to the xmin token
/// (AUDIT-EF-01) with <see cref="DbUpdateConcurrencyException"/>, and a save built on an old copy loses to
/// the one-waiting index, which it meets first because it inserts its proposal before it updates the row
/// (spec 0014). Both are a 409 over HTTP. Load, change out of band, save the old copy: repeatable, unlike a
/// real race (see <c>ConcurrencyEndpointsTests</c>).
/// </summary>
[Collection("TranslationApi")]
public sealed class TranslationConcurrencyTokenTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public TranslationConcurrencyTokenTests(TranslationSystemApiFactory factory)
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

        // The submitter's foreign key target must exist (ADR-0004).
        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(seeder);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _seederId = seeder.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Approve_WhenAConcurrentImportInvalidatesTheRowFirst_ThrowsConcurrencyAndKeepsTheInvalidation()
    {
        // Arrange
        Guid id = await SeedDraftRowAsync(gossipId: 1, polish: "Witaj");

        using IServiceScope reviewerScope = _factory.Services.CreateScope();
        ApplicationWriteDbContext reviewerContext =
            reviewerScope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation reviewerCopy = await LoadTrackedAsync(reviewerContext, id);

        // A concurrent import rewords the English.
        await ApplySourceChangeOutOfBandAsync(id, rewordedSource: "English reworded");

        TranslationProposal waiting = reviewerCopy.WaitingProposal.ShouldNotBeNull();
        Result<TranslationApproval> approveResult = reviewerCopy.Approve(waiting.Id, reviewerCopy.UpdatedAt, _seederId, Now);
        approveResult.IsSuccess.ShouldBeTrue();

        // Act and assert: the import's invalidation must stand (spec 0001).
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => reviewerContext.SaveChangesAsync());

        Translation persisted = await ReadFreshAsync(id);
        persisted.Status.ShouldBe(TranslationStatus.NeedsReview);
        persisted.Source.Text.ShouldBe("English reworded");
        persisted.PreviousSourceText.ShouldBe("English");
    }

    [Fact]
    public async Task Upsert_WhenAnotherTranslatorSavedFirst_IsRefusedByTheOneWaitingIndexAndDoesNotOverwrite()
    {
        // Arrange
        Guid id = await SeedUntranslatedRowAsync(gossipId: 2);

        using IServiceScope editorScope = _factory.Services.CreateScope();
        ApplicationWriteDbContext editorContext =
            editorScope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation editorCopy = await LoadTrackedAsync(editorContext, id);

        // Another translator commits first.
        await ProvideTranslationOutOfBandAsync(id, polish: "Pierwszy polski");

        Result<TranslationProposal> second = editorCopy.Propose(
            "Drugi polski", _seederId, TranslationProposalOrigin.Save, null, Now);
        second.IsSuccess.ShouldBeTrue();

        // Act and assert
        DbUpdateException refused = await Should.ThrowAsync<DbUpdateException>(() => editorContext.SaveChangesAsync());
        refused.InnerException.ShouldBeOfType<PostgresException>().ConstraintName
            .ShouldBe(TranslationProposalIndexNames.OneWaitingPerTranslation);

        Translation persisted = await ReadFreshAsync(id);
        persisted.TranslatedText.ShouldBe("Pierwszy polski");
        persisted.Status.ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task Propose_WhenAnotherSaveReplacedTheWaitingProposalAfterTheRowWasRead_IsAConflictNotAServerError()
    {
        // Arrange: the row and its proposal are read apart, with another save committing between the two
        // reads. Every load reads them in one statement (ADR-0078), so only a query that skips the
        // auto-includes gets here; this pins the domain's own check.
        Guid id = await SeedDraftRowAsync(gossipId: 3, polish: "Pierwszy");

        using IServiceScope editorScope = _factory.Services.CreateScope();
        ApplicationWriteDbContext editorContext =
            editorScope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation editorCopy = await LoadTrackedWithoutProposalsAsync(editorContext, id);

        await ProvideTranslationOutOfBandAsync(id, polish: "Drugi");

        await editorContext.LoadProposalsAsync(editorCopy);

        // Act
        Result<TranslationProposal> result = editorCopy.Propose(
            "Trzeci", _seederId, TranslationProposalOrigin.Save, null, Now);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.ChangedMeanwhile);
        result.Error.Type.ShouldBe(TypeOfError.Conflict);
        (await ReadFreshAsync(id)).TranslatedText.ShouldBe("Drugi");
    }

    [Fact]
    public async Task Approve_WhenAnotherApproveTookTheWaitingProposalAfterTheRowWasRead_IsAConflictNotAServerError()
    {
        // Arrange: the row and its proposal are read apart, with another approve committing between the two
        // reads. Every load reads them in one statement (ADR-0078), so only a query that skips the
        // auto-includes gets here; this pins the domain's own check.
        Guid id = await SeedDraftRowAsync(gossipId: 4, polish: "Witaj");

        using IServiceScope reviewerScope = _factory.Services.CreateScope();
        ApplicationWriteDbContext reviewerContext =
            reviewerScope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation reviewerCopy = await LoadTrackedWithoutProposalsAsync(reviewerContext, id);

        await ApproveOutOfBandAsync(id);

        await reviewerContext.LoadProposalsAsync(reviewerCopy);
        TranslationProposal waiting = reviewerCopy.WaitingProposal.ShouldNotBeNull();

        // Act
        Result<TranslationApproval> result = reviewerCopy.Approve(waiting.Id, reviewerCopy.UpdatedAt, _seederId, Now);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.ChangedMeanwhile);
        result.Error.Type.ShouldBe(TypeOfError.Conflict);
        (await ReadFreshAsync(id)).Status.ShouldBe(TranslationStatus.Approved);
    }

    private static Task<Translation> LoadTrackedAsync(ApplicationWriteDbContext dbContext, Guid id)
    {
        TranslationId translationId = TranslationId.FromValue(id);
        return dbContext.Translations.SingleAsync(translation => translation.Id == translationId);
    }

    private static Task<Translation> LoadTrackedWithoutProposalsAsync(ApplicationWriteDbContext dbContext, Guid id)
    {
        TranslationId translationId = TranslationId.FromValue(id);
        return dbContext.Translations.IgnoreAutoIncludes().SingleAsync(translation => translation.Id == translationId);
    }

    private async Task ApplySourceChangeOutOfBandAsync(Guid id, string rewordedSource)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await LoadTrackedAsync(dbContext, id);
        row.ApplySourceChange(TranslationSource.Create(rewordedSource, null, null).Value, _versionId, Now);
        await dbContext.SaveChangesAsync();
    }

    private async Task ProvideTranslationOutOfBandAsync(Guid id, string polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await LoadTrackedAsync(dbContext, id);
        await dbContext.SeedProposalAsync(row, polish, _seederId, Now);
    }

    private async Task ApproveOutOfBandAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await LoadTrackedAsync(dbContext, id);
        await dbContext.SeedApprovalAsync(row, _seederId, Now);
    }

    private async Task<Translation> ReadFreshAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        TranslationId translationId = TranslationId.FromValue(id);
        return await dbContext.Translations.AsNoTracking().SingleAsync(translation => translation.Id == translationId);
    }

    private async Task<Guid> SeedDraftRowAsync(int gossipId, string polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.CreateUntranslated(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;
        await dbContext.SeedProposalAsync(row, polish, _seederId, Now);
        return row.Id.Value;
    }

    private async Task<Guid> SeedUntranslatedRowAsync(int gossipId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.CreateUntranslated(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;
        dbContext.Translations.Add(row);
        await dbContext.SaveChangesAsync();
        return row.Id.Value;
    }
}
