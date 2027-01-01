using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The proposal of a history entry (#50). Its <c>approve</c> link on an approved proposal that is not live is
/// the restore (spec 0014). The times of a <see cref="TranslationProposalOrigin.Backfill"/> proposal are
/// approximate.
/// </summary>
/// <param name="CopiedFromCreatedAt">
/// The time of the entry that a restore or an approval again copies. <c>null</c> on any other proposal (a
/// copy of an identical text copies a proposal of another row), and when the copied entry's own time is
/// approximate.
/// </param>
public sealed record TranslationHistoryProposalResponse(
    TranslationProposalId Id,
    string Text,
    TranslationProposalOrigin Origin,
    TranslationProposalId? CopiedFromProposalId,
    DateTimeOffset? CopiedFromCreatedAt,
    TranslationProposalOutcome Outcome,
    TranslatorSummaryResponse? DecidedBy,
    DateTimeOffset? DecidedAt,
    bool IsLive) : ILinksResponse
{
    /// <inheritdoc cref="TranslationProposalResponse.RejectionReason"/>
    public string? RejectionReason { get; init; }

    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
