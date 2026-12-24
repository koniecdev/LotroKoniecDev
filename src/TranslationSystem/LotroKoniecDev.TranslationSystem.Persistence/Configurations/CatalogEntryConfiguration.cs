using LotroKoniecDev.TranslationSystem.Domain.Catalog.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class CatalogEntryConfiguration : IEntityTypeConfiguration<CatalogEntry>
{
    public void Configure(EntityTypeBuilder<CatalogEntry> builder)
    {
        builder.ToTable("CatalogEntries");

        builder.Property(catalogEntry => catalogEntry.Id)
            .ValueGeneratedNever();

        // Get-only properties. EF Core skips them unless they are mapped here.
        builder.Property(catalogEntry => catalogEntry.Did);

        builder.Property(catalogEntry => catalogEntry.Kind)
            .HasMaxLength(CatalogKind.MaxLength);

        builder.Property(catalogEntry => catalogEntry.Name)
            .HasMaxLength(CatalogEntry.NameMaxLength);

        builder.Property(catalogEntry => catalogEntry.Category)
            .HasMaxLength(CatalogEntry.CategoryMaxLength);

        builder.Property(catalogEntry => catalogEntry.Level);

        // Not on the DID alone: every bird is also an item with the same DID (ADR-0086).
        builder.HasIndex(catalogEntry => new { catalogEntry.Did, catalogEntry.Kind })
            .IsUnique();

        // Serves the list's filters and its default order, and an import that replaces a kind.
        builder.HasIndex(catalogEntry => new
        {
            catalogEntry.Kind,
            catalogEntry.Category,
            catalogEntry.Level,
            catalogEntry.Name,
        });

        // Serves the search by a part of the name.
        builder.HasIndex(catalogEntry => catalogEntry.Name)
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
    }
}
