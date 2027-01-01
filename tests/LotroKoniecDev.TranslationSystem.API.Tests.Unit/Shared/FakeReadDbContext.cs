using System.Collections.Generic;
using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CompanionDatasetAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Projections;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// <see cref="GameVersions"/> and <see cref="Translators"/> are optional: only the public progress and
/// the GDPR export read them. The catalog's text slots are the ones its entries hold. EF Core's async operators
/// run through <see cref="TestAsyncQueryProvider{T}"/>.
/// </summary>
internal sealed class FakeReadDbContext : IApplicationReadDbContext
{
    private readonly List<TranslationReadModel> _translations;
    private readonly List<GameVersionReadModel> _gameVersions;
    private readonly List<TranslatorReadModel> _translators;
    private readonly IEnumerable<TranslationProposalReadModel> _proposals;
    private readonly List<CatalogEntryReadModel> _catalogEntries;
    private readonly IEnumerable<PrecomputedTranslationFileReadModel> _storedFiles;

    public DbSet<GameVersionReadModel> GameVersions => BuildSet(_gameVersions);

    public DbSet<TranslationReadModel> Translations => BuildSet(_translations);

    /// <summary>Read when asked for, so a test can add a proposal the handler under test wrote.</summary>
    public DbSet<TranslationProposalReadModel> TranslationProposals => BuildSet(_proposals.ToList());

    /// <summary>Read when asked for, so a test can let a rebuild finish during the read.</summary>
    public DbSet<PrecomputedTranslationFileReadModel> PrecomputedTranslationFiles => BuildSet(_storedFiles.ToList());

    public DbSet<TranslatorReadModel> Translators => BuildSet(_translators);

    public DbSet<CatalogEntryReadModel> CatalogEntries => BuildSet(_catalogEntries);

    public DbSet<CatalogTextSlotReadModel> CatalogTextSlots =>
        BuildSet(_catalogEntries.SelectMany(entry => entry.TextSlots ?? []).ToList());

    public DbSet<CompanionDatasetReadModel> CompanionDatasets => BuildSet(new List<CompanionDatasetReadModel>());

    public DbSet<GlossaryEntryReadModel> GlossaryEntries => BuildSet(new List<GlossaryEntryReadModel>());

    public DbSet<GlossaryChangeReadModel> GlossaryChanges => BuildSet(new List<GlossaryChangeReadModel>());

    public FakeReadDbContext(
        IEnumerable<TranslationReadModel> translations,
        IEnumerable<GameVersionReadModel>? gameVersions = null,
        IEnumerable<TranslatorReadModel>? translators = null,
        IEnumerable<TranslationProposalReadModel>? proposals = null,
        IEnumerable<CatalogEntryReadModel>? catalogEntries = null,
        IEnumerable<PrecomputedTranslationFileReadModel>? storedFiles = null)
    {
        _translations = [.. translations];
        _gameVersions = [.. gameVersions ?? []];
        _translators = [.. translators ?? []];
        _proposals = proposals ?? [];
        _catalogEntries = [.. catalogEntries ?? []];
        _storedFiles = storedFiles ?? [];
    }

    private static DbSet<T> BuildSet<T>(List<T> source) where T : class
    {
        TestAsyncEnumerable<T> queryable = new(source);
        DbSet<T> set = Substitute.For<DbSet<T>, IQueryable<T>, IAsyncEnumerable<T>>();

        ((IQueryable<T>)set).Provider.Returns(queryable.AsQueryable().Provider);
        ((IQueryable<T>)set).Expression.Returns(((IQueryable<T>)queryable).Expression);
        ((IQueryable<T>)set).ElementType.Returns(((IQueryable<T>)queryable).ElementType);
        ((IQueryable<T>)set).GetEnumerator().Returns(_ => source.GetEnumerator());
        ((IAsyncEnumerable<T>)set).GetAsyncEnumerator(Arg.Any<CancellationToken>())
            .Returns(_ => new TestAsyncEnumerator<T>(source.GetEnumerator()));

        return set;
    }
}
