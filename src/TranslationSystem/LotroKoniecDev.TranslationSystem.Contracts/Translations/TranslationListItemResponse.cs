using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The args, the old source and the approver come from the detail endpoint. <see cref="Submitter"/> is
/// <c>null</c> while the row is untranslated. <see cref="Place"/> is opaque: a client
/// only sends it back as <see cref="ListTranslationsRequest.After"/> (ADR-0077). It is <c>null</c> when the
/// request has a sort, and on a text of a catalog entry, which is not in the list's order.
/// <see cref="ProposalToApprove"/> is the proposal a bulk approve would send: the waiting
/// one, else the live one of a row in "Do ponownego sprawdzenia" (spec 0014); <c>null</c> on any other row. A
/// client that shows its text names its author, not <see cref="Submitter"/>, who wrote <see cref="TranslatedText"/>
/// (#1544).
/// </summary>
public sealed record TranslationListItemResponse(
    TranslationId Id,
    int FileId,
    long GossipId,
    string SourceText,
    string? TranslatedText,
    TranslationStatus Status,
    TranslatorSummaryResponse? Submitter,
    DateTimeOffset UpdatedAt) : ILinksResponse
{
    public string? Place { get; init; }

    public TranslationProposalSummaryResponse? ProposalToApprove { get; init; }

    /// <summary>
    /// When the row's last text was sent back, until a newer text waits or goes live (#1345). The reason is on the
    /// detail.
    /// </summary>
    public DateTimeOffset? RejectedAt { get; init; }

    /// <inheritdoc cref="TranslationDetailResponse.TranslatedTextETag"/>
    public string TranslatedTextETag { get; init; } = string.Empty;

    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
