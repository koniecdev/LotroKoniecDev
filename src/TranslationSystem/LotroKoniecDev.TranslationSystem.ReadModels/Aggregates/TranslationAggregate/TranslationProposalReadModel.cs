using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Core.BuildingBlocks;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;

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
    public string? RejectionReason { get; init; }

    /// <summary>The row, for a query only: nothing loads it.</summary>
    public TranslationReadModel? Translation { get; init; }

    /// <summary>The proposal's author, joined so the display name can be shown (ADR-0004).</summary>
    public TranslatorReadModel? Author { get; init; }

    /// <summary>Who approved or rejected it, joined so the display name can be shown (ADR-0004).</summary>
    public TranslatorReadModel? DecidedBy { get; init; }

    /// <summary>The proposal a copy copies, joined so the history can say which version was put back (#50).</summary>
    public TranslationProposalReadModel? CopiedFrom { get; init; }
}
