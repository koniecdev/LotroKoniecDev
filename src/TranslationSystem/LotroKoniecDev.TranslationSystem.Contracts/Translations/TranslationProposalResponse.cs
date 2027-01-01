using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// One proposal as the editor shows it (spec 0014). Only answers for a signed-in translator carry it,
/// because it names its author. Its <c>approve</c> link sends this proposal's id. A copy names the
/// proposal it copies, so the editor sees that a second click of "approve again" or of a restore already
/// took effect.
/// </summary>
public sealed record TranslationProposalResponse(
    TranslationProposalId Id,
    string Text,
    TranslatorSummaryResponse Author,
    TranslationProposalOrigin Origin,
    TranslationProposalId? CopiedFromProposalId,
    TranslationProposalOutcome Outcome,
    DateTimeOffset CreatedAt,
    TranslatorSummaryResponse? DecidedBy,
    DateTimeOffset? DecidedAt) : ILinksResponse
{
    /// <summary>Why it was sent back. Set exactly on a rejected proposal.</summary>
    public string? RejectionReason { get; init; }

    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
