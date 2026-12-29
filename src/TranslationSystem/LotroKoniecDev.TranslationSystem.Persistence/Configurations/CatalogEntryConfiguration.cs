using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class CatalogEntryConfiguration : IEntityTypeConfiguration<CatalogEntry>
{
    public const string TableName = "CatalogEntries";

    private const int KindMaxLength = 50;

    public void Configure(EntityTypeBuilder<CatalogEntry> builder)
    {
        builder.ToTable(TableName);

        builder.Property(catalogEntry => catalogEntry.Id)
            .ValueGeneratedNever();

        // Converters, not ComplexProperty or OwnsOne, because these columns share an index with other columns
        // (ADR-0079). A read goes through Create, the only way to build one of these values.
        builder.Property(catalogEntry => catalogEntry.Did)
            .HasConversion(did => did.Value, value => CatalogEntryDid.Create(value).Value);

        builder.Property(catalogEntry => catalogEntry.Name)
            .HasConversion(name => name.Value, value => CatalogEntryName.Create(value).Value)
            .HasMaxLength(CatalogEntryName.MaxLength);

        builder.Property(catalogEntry => catalogEntry.Category)
            .HasConversion(category => category!.Value, value => CatalogEntryCategory.Create(value).Value)
            .HasMaxLength(CatalogEntryCategory.MaxLength);

        builder.Property(catalogEntry => catalogEntry.Kind)
            .HasConversion<string>()
            .HasMaxLength(KindMaxLength);

        // A get-only property. EF Core skips it unless it is mapped here.
        builder.Property(catalogEntry => catalogEntry.Level);

        // Cascade, so an import that replaces a kind deletes only the entries.
        builder.HasMany(catalogEntry => catalogEntry.TextSlots)
            .WithOne()
            .HasForeignKey(catalogTextSlot => catalogTextSlot.EntryId)
            .OnDelete(DeleteBehavior.Cascade);

        // Every load brings the texts, so no load returns half an aggregate (ADR-0079 §1).
        builder.Navigation(catalogEntry => catalogEntry.TextSlots).AutoInclude();

        // Not on the DID alone: every bird is also an item with the same DID (ADR-0086).
        builder.HasIndex(catalogEntry => new { catalogEntry.Did, catalogEntry.Kind })
            .IsUnique();

        // Serves the list's filters, the category part of its default order, and an import that replaces a kind.
        // The level codes come after the real levels, so PostgreSQL sorts the rest inside each category.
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
