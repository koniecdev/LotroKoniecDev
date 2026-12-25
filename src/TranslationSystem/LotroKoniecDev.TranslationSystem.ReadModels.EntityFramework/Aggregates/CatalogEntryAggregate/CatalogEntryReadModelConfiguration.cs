using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Aggregates.CatalogEntryAggregate;

public sealed class CatalogEntryReadModelConfiguration : IEntityTypeConfiguration<CatalogEntryReadModel>
{
    public void Configure(EntityTypeBuilder<CatalogEntryReadModel> builder)
    {
        builder.ToTable("CatalogEntries");

        builder.Property(catalogEntry => catalogEntry.Id)
            .ValueGeneratedNever();
    }
}
