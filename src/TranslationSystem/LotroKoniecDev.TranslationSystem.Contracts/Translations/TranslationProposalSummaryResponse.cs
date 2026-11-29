using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The proposal a bulk approve would send for a list row (spec 0014). It carries no author, because
/// anyone may read the list (INV-0.7).
/// </summary>
public sealed record TranslationProposalSummaryResponse(
    TranslationProposalId Id,
    string Text,
    TranslationProposalOutcome Outcome) : ILinksResponse
{
    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
