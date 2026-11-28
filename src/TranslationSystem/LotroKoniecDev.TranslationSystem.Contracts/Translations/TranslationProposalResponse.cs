using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// One proposal as the editor shows it (spec 0014). Only answers for a signed-in translator carry it,
/// because it names its author. Its <c>approve</c> link sends this proposal's id.
/// </summary>
public sealed record TranslationProposalResponse(
    TranslationProposalId Id,
    string Text,
    TranslatorSummaryResponse Author,
    TranslationProposalOrigin Origin,
    TranslationProposalOutcome Outcome,
    DateTimeOffset CreatedAt,
    TranslatorSummaryResponse? DecidedBy,
    DateTimeOffset? DecidedAt) : ILinksResponse
{
    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
