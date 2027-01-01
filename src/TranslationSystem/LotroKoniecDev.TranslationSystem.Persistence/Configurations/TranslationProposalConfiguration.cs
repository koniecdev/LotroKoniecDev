using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class TranslationProposalConfiguration : IEntityTypeConfiguration<TranslationProposal>
{
    public const string TableName = "TranslationProposals";

    private const string TextColumn = nameof(TranslationProposal.Text);
    private const string TextLengthConstraint = "CK_TranslationProposals_Text_MaxLength";
    private const string DecisionConstraint = "CK_TranslationProposals_Decision";
    private const string RejectionReasonConstraint = "CK_TranslationProposals_RejectionReason";

    public void Configure(EntityTypeBuilder<TranslationProposal> builder)
    {
        string outcome = $"\"{nameof(TranslationProposal.Outcome)}\"";
        string decidedAt = $"\"{nameof(TranslationProposal.DecidedAt)}\"";
        string decidedById = $"\"{nameof(TranslationProposal.DecidedById)}\"";
        string waiting = $"'{nameof(TranslationProposalOutcome.Waiting)}'";
        string approved = $"'{nameof(TranslationProposalOutcome.Approved)}'";
        string rejected = $"'{nameof(TranslationProposalOutcome.Rejected)}'";

        builder.ToTable(TableName, table =>
        {
            // The set-based paths of #1372 and #1373 skip the validator (ADR-0043 §2, spec 0014).
            table.HasCheckConstraint(
                TextLengthConstraint,
                $"length(\"{TextColumn}\") <= {DatFormatConstants.MaxTranslatedTextLength}");

            // A waiting proposal has no decision yet; an approval and a rejection always name who
            // decided. A replaced proposal has a time but nobody decided it.
            table.HasCheckConstraint(
                DecisionConstraint,
                $"({outcome} = {waiting} AND {decidedAt} IS NULL AND {decidedById} IS NULL) "
                + $"OR ({outcome} <> {waiting} AND {decidedAt} IS NOT NULL "
                + $"AND ({outcome} NOT IN ({approved}, {rejected}) OR {decidedById} IS NOT NULL))");

            table.HasCheckConstraint(
                RejectionReasonConstraint,
                $"({outcome} = {rejected}) = (\"{nameof(TranslationProposal.RejectionReason)}\" IS NOT NULL)");
        });

        builder.Property(proposal => proposal.Id)
            .ValueGeneratedNever();

        builder.ComplexProperty(proposal => proposal.Text, complexBuilder =>
            complexBuilder.Property(text => text.Value)
                .HasColumnName(TextColumn));

        builder.ComplexProperty(proposal => proposal.RejectionReason, reasonBuilder =>
        {
            reasonBuilder.IsRequired(false);
            reasonBuilder.Property(reason => reason.Value)
                .HasColumnName(nameof(TranslationProposal.RejectionReason))
                .HasMaxLength(TranslationRejectionLimits.MaxReasonLength);
        });

        builder.Property(proposal => proposal.TranslationId)
            .HasColumnName(nameof(TranslationProposal.TranslationId));

        builder.HasOne<Translation>()
            .WithMany()
            .HasForeignKey(proposal => proposal.TranslationId)
            .OnDelete(DeleteBehavior.Restrict);

        // Local keys to Translators (ADR-0004). Restrict keeps the work when an account goes; erasure
        // anonymises the profile instead (ADR-0065).
        builder.Property(proposal => proposal.AuthorId)
            .HasColumnName(nameof(TranslationProposal.AuthorId));

        builder.HasOne<Translator>()
            .WithMany()
            .HasForeignKey(proposal => proposal.AuthorId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(proposal => proposal.DecidedById)
            .HasColumnName(nameof(TranslationProposal.DecidedById));

        builder.HasOne<Translator>()
            .WithMany()
            .HasForeignKey(proposal => proposal.DecidedById)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(proposal => proposal.CopiedFromProposalId)
            .HasColumnName(nameof(TranslationProposal.CopiedFromProposalId));

        builder.HasOne<TranslationProposal>()
            .WithMany()
            .HasForeignKey(proposal => proposal.CopiedFromProposalId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(proposal => proposal.Origin)
            .HasConversion<string>()
            .HasMaxLength(EnumConsts.MaxLength);

        builder.Property(proposal => proposal.Outcome)
            .HasConversion<string>()
            .HasMaxLength(EnumConsts.MaxLength);

        // A get-only property. EF Core skips it unless it is mapped here.
        builder.Property(proposal => proposal.CreatedAt);

        builder.Property(proposal => proposal.WrittenAt);

        // The history, newest first, and the foreign key's own index: without it the unique index
        // below would be the only one that starts with TranslationId.
        builder.HasIndex(proposal => new { proposal.TranslationId, proposal.CreatedAt });

        // At most one waiting proposal per translation (spec 0014, ADR-0078 §4). Outcome is in the key on
        // purpose: only then does EF see the old proposal's key change and send "mark it replaced" before
        // "insert the new one" in one SaveChanges. Never add a foreign key from an older proposal to a
        // newer one: it closes a cycle, EF then drops this order without a word, and every replace fails.
        // The order tests in the integration suite pin it.
        builder.HasIndex(proposal => new { proposal.TranslationId, proposal.Outcome })
            .IsUnique()
            .HasFilter($"{outcome} = {waiting}")
            .HasDatabaseName(TranslationProposalIndexNames.OneWaitingPerTranslation);
    }
}
