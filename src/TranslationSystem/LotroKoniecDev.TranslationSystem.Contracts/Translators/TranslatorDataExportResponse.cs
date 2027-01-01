using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translators;

/// <summary>
/// The caller's TMS-side personal data for the GDPR Art. 15 export (ADR-0032). Row ids only, never the
/// texts: the catalog is not personal data, the link between the user and a row is. The reason of a send-back is
/// there, because one person wrote it about another person's work.
/// <see cref="Profile"/> is <c>null</c> when the identity never got a profile, and then the
/// contribution lists are empty too.
/// </summary>
public sealed record TranslatorDataExportResponse(
    TranslatorProfileExportDto? Profile,
    ContributionSummaryDto Contributions);

public sealed record TranslatorProfileExportDto(
    TranslatorId TranslatorId,
    IdentityId IdentityId,
    string DisplayName,
    string? Email,
    DateTimeOffset ProvisionedAt);

/// <summary>
/// A submitted row is never <see cref="TranslationStatus.Untranslated"/>, so the three submitted
/// counters add up to <see cref="SubmittedTotal"/>. The rows come from the row's author and approver;
/// <see cref="Proposals"/> and <see cref="DecidedProposals"/> list every proposal the person wrote or
/// decided (spec 0014, ADR-0032).
/// </summary>
public sealed record ContributionSummaryDto(
    int SubmittedTotal,
    int SubmittedDraft,
    int SubmittedApproved,
    int SubmittedNeedsReview,
    int ApprovedTotal,
    IReadOnlyList<ContributionRowDto> SubmittedRows,
    IReadOnlyList<ContributionRowDto> ApprovedRows)
{
    public IReadOnlyList<ContributionProposalDto> Proposals { get; init; } = [];

    public IReadOnlyList<ContributionProposalDto> DecidedProposals { get; init; } = [];

    /// <summary>Every change of the glossary the person made (spec 0024).</summary>
    public IReadOnlyList<ContributionGlossaryChangeDto> GlossaryChanges { get; init; } = [];

    /// <summary>Every catalog import the person made, without the label they gave it (spec 0008).</summary>
    public IReadOnlyList<ContributionCatalogImportDto> CatalogImports { get; init; } = [];
}

public sealed record ContributionGlossaryChangeDto(
    GlossaryChangeId ChangeId,
    GlossaryEntryId EntryId,
    GlossaryChangeKind Kind,
    DateTimeOffset ChangedAt);

public sealed record ContributionCatalogImportDto(
    CompanionDatasetId DatasetId,
    DateTimeOffset ImportedAt);

public sealed record ContributionRowDto(
    TranslationId Id,
    int FileId,
    long GossipId,
    TranslationStatus Status);

/// <summary>
/// One proposal, with the exact times its text was written and it was decided. A copy made by an approval
/// again or by a restore keeps the time its text was written, not the time of the approval. A proposal from the backfill
/// carries no time: its time is the row's last change, not the person's act (ADR-0032 amendment of
/// 2026-11-28). A copy of a backfill proposal carries no written time for the same reason.
/// </summary>
public sealed record ContributionProposalDto(
    TranslationProposalId ProposalId,
    TranslationId TranslationId,
    int FileId,
    long GossipId,
    TranslationProposalOrigin Origin,
    TranslationProposalOutcome Outcome,
    DateTimeOffset? WrittenAt,
    DateTimeOffset? DecidedAt,
    string? RejectionReason);
