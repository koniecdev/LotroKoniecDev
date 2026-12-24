using LotroKoniecDev.TranslationSystem.ReadModels.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Catalog;

public sealed class CatalogTextSlotReadModelConfiguration : IEntityTypeConfiguration<CatalogTextSlotReadModel>
{
    public void Configure(EntityTypeBuilder<CatalogTextSlotReadModel> builder)
    {
        builder.ToTable("CatalogTextSlots");

        builder.Property(catalogTextSlot => catalogTextSlot.Id)
            .ValueGeneratedNever();
    }
}
