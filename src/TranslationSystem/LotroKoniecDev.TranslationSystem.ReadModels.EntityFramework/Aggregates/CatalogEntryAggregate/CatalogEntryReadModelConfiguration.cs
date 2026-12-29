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

        // Both ends in one mapping. With one mapping per side EF Core looks for a column that does not exist.
        builder.HasMany(catalogEntry => catalogEntry.TextSlots)
            .WithOne(catalogTextSlot => catalogTextSlot.Entry)
            .HasForeignKey(catalogTextSlot => catalogTextSlot.EntryId);
    }
}
