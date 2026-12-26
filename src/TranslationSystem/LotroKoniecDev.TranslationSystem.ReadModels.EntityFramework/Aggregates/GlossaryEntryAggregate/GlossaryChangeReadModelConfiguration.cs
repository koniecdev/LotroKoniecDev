using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Aggregates.GlossaryEntryAggregate;

public sealed class GlossaryChangeReadModelConfiguration : IEntityTypeConfiguration<GlossaryChangeReadModel>
{
    public void Configure(EntityTypeBuilder<GlossaryChangeReadModel> builder)
    {
        builder.ToTable("GlossaryChanges");

        builder.Property(change => change.Id)
            .ValueGeneratedNever();

        builder.Property(change => change.Kind)
            .HasConversion<string>();

        builder.HasOne(change => change.Author)
            .WithMany()
            .HasForeignKey(change => change.AuthorId);
    }
}
