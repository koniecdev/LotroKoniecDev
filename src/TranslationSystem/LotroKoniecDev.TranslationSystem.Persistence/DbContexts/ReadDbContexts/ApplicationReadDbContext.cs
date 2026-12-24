using LotroKoniecDev.TranslationSystem.Persistence.Converters;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Catalog;
using LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework;
using LotroKoniecDev.TranslationSystem.ReadModels.Projections;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;

internal sealed class ApplicationReadDbContext : DbContext, IApplicationReadDbContext
{
    public ApplicationReadDbContext(DbContextOptions<ApplicationReadDbContext> options) : base(options)
    {
    }

    public DbSet<GameVersionReadModel> GameVersions => Set<GameVersionReadModel>();

    public DbSet<TranslationReadModel> Translations => Set<TranslationReadModel>();

    public DbSet<TranslationProposalReadModel> TranslationProposals => Set<TranslationProposalReadModel>();

    public DbSet<PrecomputedTranslationFileReadModel> PrecomputedTranslationFiles => Set<PrecomputedTranslationFileReadModel>();

    public DbSet<TranslatorReadModel> Translators => Set<TranslatorReadModel>();

    public DbSet<CatalogEntryReadModel> CatalogEntries => Set<CatalogEntryReadModel>();

    public DbSet<CatalogTextSlotReadModel> CatalogTextSlots => Set<CatalogTextSlotReadModel>();

    public DbSet<CompanionDatasetReadModel> CompanionDatasets => Set<CompanionDatasetReadModel>();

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
