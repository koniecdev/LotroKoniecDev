using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Core.BuildingBlocks;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;

public sealed record TranslationReadModel(
    TranslationId Id,
    int FileId,
    long GossipId,
    string SourceText,
    string? ArgsOrder,
    string? ArgsId,
    string? TranslatedText,
    string? PreviousSourceText,
    TranslatorId? SubmittedById,
    TranslatorId? ApprovedById,
    TranslationStatus Status,
    GameVersionId IntroducedInVersion,
    GameVersionId? LastSourceChangeInVersion,
    GameVersionId? RemovedInVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt) : IReadOnlyEntity<TranslationId>
{
    public TranslationProposalId? WaitingProposalId { get; init; }

    public TranslationProposalId? LiveProposalId { get; init; }

    /// <summary>The deploy-window stamp (spec 0014); read with <c>ProposalStamp.IsOutOfStep</c>.</summary>
    public DateTimeOffset? ProposalStampAt { get; init; }

    public bool? ProposalStampNeedsReview { get; init; }

    /// <summary>The translator who sent the Polish, joined so the display name can be shown (ADR-0004).</summary>
    public TranslatorReadModel? SubmittedBy { get; init; }

    /// <summary>The reviewer who approved the row, joined so the display name can be shown (ADR-0004).</summary>
    public TranslatorReadModel? ApprovedBy { get; init; }

    public TranslationProposalReadModel? WaitingProposal { get; init; }

    public TranslationProposalReadModel? LiveProposal { get; init; }
}
