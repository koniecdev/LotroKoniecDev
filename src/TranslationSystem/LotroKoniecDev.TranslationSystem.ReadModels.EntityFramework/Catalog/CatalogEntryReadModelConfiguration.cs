using LotroKoniecDev.TranslationSystem.ReadModels.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Catalog;

public sealed class CatalogEntryReadModelConfiguration : IEntityTypeConfiguration<CatalogEntryReadModel>
{
    public void Configure(EntityTypeBuilder<CatalogEntryReadModel> builder)
    {
        builder.ToTable("CatalogEntries");

        builder.Property(catalogEntry => catalogEntry.Id)
            .ValueGeneratedNever();
    }
}
