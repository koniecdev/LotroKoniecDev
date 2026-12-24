using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Persistence.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class CompanionDatasetConfiguration : IEntityTypeConfiguration<CompanionDataset>
{
    public void Configure(EntityTypeBuilder<CompanionDataset> builder)
    {
        builder.ToTable("CompanionDatasets");

        builder.Property(companionDataset => companionDataset.Id)
            .ValueGeneratedNever();

        // Get-only properties. EF Core skips them unless they are mapped here.
        builder.Property(companionDataset => companionDataset.Label)
            .HasMaxLength(CompanionDataset.LabelMaxLength);

        builder.ComplexCollection(
            companionDataset => companionDataset.PerKind,
            perKindBuilder => perKindBuilder.ToJson(nameof(CompanionDataset.PerKind)));

        builder.Property(companionDataset => companionDataset.ImportedAt);

        // The translator who imported it, by id only (ADR-0079 §2). Restrict, because an audit row must
        // keep its author; an erased account keeps its profile row (ADR-0065).
        builder.Property(companionDataset => companionDataset.ImportedById)
            .HasColumnName(nameof(CompanionDataset.ImportedById));

        builder.HasOne<Translator>()
            .WithMany()
            .HasForeignKey(companionDataset => companionDataset.ImportedById)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
