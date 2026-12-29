using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class CatalogTextSlotConfiguration : IEntityTypeConfiguration<CatalogTextSlot>
{
    public const string TableName = "CatalogTextSlots";

    public void Configure(EntityTypeBuilder<CatalogTextSlot> builder)
    {
        builder.ToTable(TableName);

        builder.Property(catalogTextSlot => catalogTextSlot.Id)
            .ValueGeneratedNever();

        // Get-only properties. EF Core skips them unless they are mapped here.
        builder.Property(catalogTextSlot => catalogTextSlot.EntryId)
            .HasColumnName(nameof(CatalogTextSlot.EntryId));

        builder.Property(catalogTextSlot => catalogTextSlot.ObjectiveIndex);

        builder.Property(catalogTextSlot => catalogTextSlot.SortOrder);

        builder.ComplexProperty(catalogTextSlot => catalogTextSlot.Role, roleBuilder =>
            roleBuilder.Property(role => role.Value)
                .HasColumnName(nameof(CatalogTextSlot.Role))
                .HasMaxLength(CatalogTextRole.MaxLength));

        // OwnsOne, not ComplexProperty, because it needs an index.
        builder.OwnsOne(catalogTextSlot => catalogTextSlot.FragmentKey, ownedBuilder =>
        {
            ownedBuilder.Property(key => key.FileId)
                .HasColumnName(nameof(FragmentKey.FileId));

            ownedBuilder.Property(key => key.GossipId)
                .HasColumnName(nameof(FragmentKey.GossipId));

            // Serves the way back, from a text to its entries. Not a foreign key, because the row may be
            // missing, and not unique, because entries share texts (spec 0008).
            ownedBuilder.HasIndex(key => new { key.FileId, key.GossipId });
        });

        builder.HasIndex(catalogTextSlot => new { catalogTextSlot.EntryId, catalogTextSlot.SortOrder })
            .IsUnique();
    }
}
