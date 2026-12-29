using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class CompanionDatasetConfiguration : IEntityTypeConfiguration<CompanionDataset>
{
    public const string TableName = "CompanionDatasets";

    private const string PerKindField = "_perKind";

    public void Configure(EntityTypeBuilder<CompanionDataset> builder)
    {
        builder.ToTable(TableName);

        builder.Property(companionDataset => companionDataset.Id)
            .ValueGeneratedNever();

        builder.ComplexProperty(companionDataset => companionDataset.Label, labelBuilder =>
            labelBuilder.Property(label => label.Value)
                .HasColumnName(nameof(CompanionDataset.Label))
                .HasMaxLength(CompanionDatasetLabel.MaxLength));

        // The private field, because EF Core 10 needs a list that it can fill, and a public one could be
        // changed (ADR-0079).
        builder.Ignore(companionDataset => companionDataset.PerKind);
        builder.ComplexCollection<List<CompanionKindCounts>, CompanionKindCounts>(PerKindField, perKindBuilder =>
        {
            perKindBuilder.ToJson(nameof(CompanionDataset.PerKind));
            perKindBuilder.Property(counts => counts.Kind)
                .HasConversion<string>();
        });

        // A get-only property. EF Core skips it unless it is mapped here.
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
