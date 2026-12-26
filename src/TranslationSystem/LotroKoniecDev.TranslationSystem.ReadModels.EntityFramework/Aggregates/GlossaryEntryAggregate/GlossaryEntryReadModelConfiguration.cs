using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Aggregates.GlossaryEntryAggregate;

public sealed class GlossaryEntryReadModelConfiguration : IEntityTypeConfiguration<GlossaryEntryReadModel>
{
    public void Configure(EntityTypeBuilder<GlossaryEntryReadModel> builder)
    {
        builder.ToTable("GlossaryEntries");

        builder.Property(entry => entry.Id)
            .ValueGeneratedNever();
    }
}
