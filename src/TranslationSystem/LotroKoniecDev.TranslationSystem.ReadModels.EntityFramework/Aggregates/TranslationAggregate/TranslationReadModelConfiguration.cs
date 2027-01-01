using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework.Aggregates.TranslationAggregate;

public sealed class TranslationReadModelConfiguration : IEntityTypeConfiguration<TranslationReadModel>
{
    public void Configure(EntityTypeBuilder<TranslationReadModel> builder)
    {
        builder.ToTable("Translations");

        builder.Property(translationReadModel => translationReadModel.Id)
            .ValueGeneratedNever();

        builder.Property(translationReadModel => translationReadModel.Status)
            .HasConversion<string>();

        // Both optional: a new row has no submitter yet, and no approver until someone approves it.
        builder.HasOne(translationReadModel => translationReadModel.SubmittedBy)
            .WithMany()
            .HasForeignKey(translationReadModel => translationReadModel.SubmittedById);

        builder.HasOne(translationReadModel => translationReadModel.ApprovedBy)
            .WithMany()
            .HasForeignKey(translationReadModel => translationReadModel.ApprovedById);

        builder.HasOne(translationReadModel => translationReadModel.WaitingProposal)
            .WithMany()
            .HasForeignKey(translationReadModel => translationReadModel.WaitingProposalId);

        builder.HasOne(translationReadModel => translationReadModel.LiveProposal)
            .WithMany()
            .HasForeignKey(translationReadModel => translationReadModel.LiveProposalId);

        builder.HasOne(translationReadModel => translationReadModel.RejectedProposal)
            .WithMany()
            .HasForeignKey(translationReadModel => translationReadModel.RejectedProposalId);

        // Both ends in one mapping. With one mapping per side EF Core looks for a column that does not exist.
        builder.HasMany(translationReadModel => translationReadModel.Proposals)
            .WithOne(proposalReadModel => proposalReadModel.Translation)
            .HasForeignKey(proposalReadModel => proposalReadModel.TranslationId);
    }
}
