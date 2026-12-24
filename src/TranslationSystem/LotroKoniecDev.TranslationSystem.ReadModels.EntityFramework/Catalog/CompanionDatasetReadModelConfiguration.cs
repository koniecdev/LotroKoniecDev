using LotroKoniecDev.TranslationSystem.ReadModels.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Catalog;

public sealed class CompanionDatasetReadModelConfiguration : IEntityTypeConfiguration<CompanionDatasetReadModel>
{
    public void Configure(EntityTypeBuilder<CompanionDatasetReadModel> builder)
    {
        builder.ToTable("CompanionDatasets");

        builder.Property(companionDataset => companionDataset.Id)
            .ValueGeneratedNever();

        builder.ComplexCollection(
            companionDataset => companionDataset.PerKind,
            perKindBuilder => perKindBuilder.ToJson(nameof(CompanionDatasetReadModel.PerKind)));
    }
}
