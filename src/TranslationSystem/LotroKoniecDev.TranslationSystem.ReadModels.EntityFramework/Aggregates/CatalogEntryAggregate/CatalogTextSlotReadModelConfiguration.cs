using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Aggregates.CatalogEntryAggregate;

public sealed class CatalogTextSlotReadModelConfiguration : IEntityTypeConfiguration<CatalogTextSlotReadModel>
{
    public void Configure(EntityTypeBuilder<CatalogTextSlotReadModel> builder)
    {
        builder.ToTable("CatalogTextSlots");

        builder.Property(catalogTextSlot => catalogTextSlot.Id)
            .ValueGeneratedNever();
    }
}
