using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CompanionDatasetAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Projections;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;

public interface IApplicationReadDbContext
{
    DbSet<GameVersionReadModel> GameVersions { get; }

    DbSet<TranslationReadModel> Translations { get; }

    DbSet<TranslationProposalReadModel> TranslationProposals { get; }

    DbSet<PrecomputedTranslationFileReadModel> PrecomputedTranslationFiles { get; }

    DbSet<TranslatorReadModel> Translators { get; }

    DbSet<CatalogEntryReadModel> CatalogEntries { get; }

    DbSet<CatalogTextSlotReadModel> CatalogTextSlots { get; }

    DbSet<CompanionDatasetReadModel> CompanionDatasets { get; }

    DbSet<GlossaryEntryReadModel> GlossaryEntries { get; }

    DbSet<GlossaryChangeReadModel> GlossaryChanges { get; }
}
