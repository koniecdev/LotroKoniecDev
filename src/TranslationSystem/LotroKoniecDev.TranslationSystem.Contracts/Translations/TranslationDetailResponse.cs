using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// Everything the editor needs. <see cref="PreviousSourceText"/> is the old English kept when a game
/// update invalidated the row. <see cref="Submitter"/> is <c>null</c> while the row is untranslated,
/// <see cref="Approver"/> before the first approval. <see cref="TranslatedText"/> is the live text, or the
/// waiting one when nothing is live; <see cref="LiveProposal"/> and <see cref="WaitingProposal"/> name them
/// (spec 0014). <see cref="Memberships"/> are the catalog entries that name this text or have it, still live, in
/// their own file (spec 0008).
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
    /// The text that was sent back last, with its reason, until a newer text waits or goes live (#1345). It is not
    /// in <see cref="TranslatedText"/>.
    /// </summary>
    public TranslationProposalResponse? RejectedProposal { get; init; }

    /// <summary>
    /// The entity tag of the text the row shows: the waiting text, else <see cref="TranslatedText"/> (#1589). A
    /// save copies it as it is into <c>If-Match</c>. It is a quoted run of 1 to 64 ASCII letters or digits.
    /// </summary>
    public string TranslatedTextETag { get; init; } = string.Empty;

    /// <summary>
    /// The glossary terms in <see cref="SourceText"/>, in their order in the text (spec 0024). They come with
    /// the row, so the editor and the list check the Polish with no request of their own.
    /// </summary>
    public IReadOnlyList<GlossaryTermResponse> GlossaryTerms { get; init; } = [];

    public IReadOnlyList<CatalogEntryMembershipResponse> Memberships { get; init; } = [];

    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
