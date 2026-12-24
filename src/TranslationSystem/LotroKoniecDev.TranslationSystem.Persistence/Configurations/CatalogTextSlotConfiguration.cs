using LotroKoniecDev.TranslationSystem.Persistence.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class CatalogTextSlotConfiguration : IEntityTypeConfiguration<CatalogTextSlot>
{
    public void Configure(EntityTypeBuilder<CatalogTextSlot> builder)
    {
        builder.ToTable("CatalogTextSlots");

        builder.Property(catalogTextSlot => catalogTextSlot.Id)
            .ValueGeneratedNever();

        // Get-only properties. EF Core skips them unless they are mapped here.
        builder.Property(catalogTextSlot => catalogTextSlot.EntryId)
            .HasColumnName(nameof(CatalogTextSlot.EntryId));

        builder.Property(catalogTextSlot => catalogTextSlot.Role)
            .HasMaxLength(CatalogTextSlot.RoleMaxLength);

        builder.Property(catalogTextSlot => catalogTextSlot.ObjectiveIndex);

        builder.Property(catalogTextSlot => catalogTextSlot.SortOrder);

        builder.Property(catalogTextSlot => catalogTextSlot.FileId);

        builder.Property(catalogTextSlot => catalogTextSlot.GossipId);

        // Cascade, so an import that replaces a kind deletes only the entries.
        builder.HasOne<CatalogEntry>()
            .WithMany()
            .HasForeignKey(catalogTextSlot => catalogTextSlot.EntryId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(catalogTextSlot => new { catalogTextSlot.EntryId, catalogTextSlot.SortOrder })
            .IsUnique();

        // Serves the way back, from a text to its entries. Not a foreign key, because the row may be
        // missing, and not unique, because entries share texts (spec 0008).
        builder.HasIndex(catalogTextSlot => new { catalogTextSlot.FileId, catalogTextSlot.GossipId });
    }
}
