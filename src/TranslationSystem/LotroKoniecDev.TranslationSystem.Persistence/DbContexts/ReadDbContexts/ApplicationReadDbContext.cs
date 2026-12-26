using LotroKoniecDev.TranslationSystem.Persistence.Converters;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CompanionDatasetAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework;
using LotroKoniecDev.TranslationSystem.ReadModels.Projections;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;

internal sealed class ApplicationReadDbContext : DbContext, IApplicationReadDbContext
{
    public DbSet<GameVersionReadModel> GameVersions => Set<GameVersionReadModel>();

    public DbSet<TranslationReadModel> Translations => Set<TranslationReadModel>();

    public DbSet<TranslationProposalReadModel> TranslationProposals => Set<TranslationProposalReadModel>();

    public DbSet<PrecomputedTranslationFileReadModel> PrecomputedTranslationFiles => Set<PrecomputedTranslationFileReadModel>();

    public DbSet<TranslatorReadModel> Translators => Set<TranslatorReadModel>();

    public DbSet<CatalogEntryReadModel> CatalogEntries => Set<CatalogEntryReadModel>();

    public DbSet<CatalogTextSlotReadModel> CatalogTextSlots => Set<CatalogTextSlotReadModel>();

    public DbSet<CompanionDatasetReadModel> CompanionDatasets => Set<CompanionDatasetReadModel>();

    public DbSet<GlossaryEntryReadModel> GlossaryEntries => Set<GlossaryEntryReadModel>();

    public DbSet<GlossaryChangeReadModel> GlossaryChanges => Set<GlossaryChangeReadModel>();

    public ApplicationReadDbContext(DbContextOptions<ApplicationReadDbContext> options) : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.RegisterAllStronglyTypedIdConverters();
        base.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(DatabaseSchemas.Translation);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IReadModelsEntityFrameworkAssemblyReference).Assembly);

        base.OnModelCreating(modelBuilder);
    }
}
