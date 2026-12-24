using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// Everything the editor needs. <see cref="PreviousSourceText"/> is the old English kept when a game
/// update invalidated the row. <see cref="Submitter"/> is <c>null</c> while the row is untranslated,
/// <see cref="Approver"/> before the first approval. <see cref="TranslatedText"/> is the live text, or the
/// waiting one when nothing is live; <see cref="LiveProposal"/> and <see cref="WaitingProposal"/> name them
/// (spec 0014).
/// </summary>
public sealed record TranslationDetailResponse(
    TranslationId Id,
    int FileId,
    long GossipId,
    string SourceText,
    string? ArgsOrder,
    string? ArgsId,
    string? TranslatedText,
    string? PreviousSourceText,
    TranslatorSummaryResponse? Submitter,
    TranslatorSummaryResponse? Approver,
    TranslationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt) : ILinksResponse
{
    public TranslationProposalResponse? LiveProposal { get; init; }

    public TranslationProposalResponse? WaitingProposal { get; init; }

    /// <summary>
    /// The entity tag of the text the row shows: the waiting text, else <see cref="TranslatedText"/> (#1589). A
    /// save copies it as it is into <c>If-Match</c>. It is a quoted run of 1 to 64 ASCII letters or digits.
    /// </summary>
    public string TranslatedTextETag { get; init; } = string.Empty;

    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
