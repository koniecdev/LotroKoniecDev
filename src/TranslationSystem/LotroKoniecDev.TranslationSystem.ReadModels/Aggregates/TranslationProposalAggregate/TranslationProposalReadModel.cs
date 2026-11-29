using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Core.BuildingBlocks;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationProposalAggregate;

public sealed record TranslationProposalReadModel(
    TranslationProposalId Id,
    TranslationId TranslationId,
    string Text,
    TranslatorId AuthorId,
    DateTimeOffset CreatedAt,
    DateTimeOffset WrittenAt,
    TranslationProposalOrigin Origin,
    TranslationProposalId? CopiedFromProposalId,
    TranslationProposalOutcome Outcome,
    TranslatorId? DecidedById,
    DateTimeOffset? DecidedAt) : IReadOnlyEntity<TranslationProposalId>
{
    /// <summary>The proposal's author, joined so the display name can be shown (ADR-0004).</summary>
    public TranslatorReadModel? Author { get; init; }

    /// <summary>Who approved or rejected it, joined so the display name can be shown (ADR-0004).</summary>
    public TranslatorReadModel? DecidedBy { get; init; }
}
