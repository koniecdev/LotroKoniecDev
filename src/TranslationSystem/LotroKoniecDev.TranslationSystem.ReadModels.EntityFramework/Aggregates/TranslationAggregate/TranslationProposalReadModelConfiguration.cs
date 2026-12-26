using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Aggregates.TranslationAggregate;

public sealed class TranslationProposalReadModelConfiguration : IEntityTypeConfiguration<TranslationProposalReadModel>
{
    public void Configure(EntityTypeBuilder<TranslationProposalReadModel> builder)
    {
        builder.ToTable("TranslationProposals");

        builder.Property(proposalReadModel => proposalReadModel.Id)
            .ValueGeneratedNever();

        builder.Property(proposalReadModel => proposalReadModel.Origin)
            .HasConversion<string>();

        builder.Property(proposalReadModel => proposalReadModel.Outcome)
            .HasConversion<string>();

        builder.HasOne(proposalReadModel => proposalReadModel.Author)
            .WithMany()
            .HasForeignKey(proposalReadModel => proposalReadModel.AuthorId);

        // Optional: a waiting or a replaced proposal has nobody who decided it.
        builder.HasOne(proposalReadModel => proposalReadModel.DecidedBy)
            .WithMany()
            .HasForeignKey(proposalReadModel => proposalReadModel.DecidedById);

        // Optional: only a copy names the proposal it copies.
        builder.HasOne(proposalReadModel => proposalReadModel.CopiedFrom)
            .WithMany()
            .HasForeignKey(proposalReadModel => proposalReadModel.CopiedFromProposalId);
    }
}
