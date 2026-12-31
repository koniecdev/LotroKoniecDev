using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The proposal a bulk approve would send for a list row (spec 0014). It carries its own author, so a client
/// that shows this text names the person who wrote it (#1544).
/// </summary>
public sealed record TranslationProposalSummaryResponse(
    TranslationProposalId Id,
    string Text,
    TranslatorSummaryResponse Author,
    TranslationProposalOutcome Outcome) : ILinksResponse
{
    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
