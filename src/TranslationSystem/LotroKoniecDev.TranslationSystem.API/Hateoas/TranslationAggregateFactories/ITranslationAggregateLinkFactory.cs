using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;

/// <summary>
/// Never offers an action that would lead nowhere, except an <c>approve</c> of a text with a wrong marker
/// count (see <see cref="CreateProposalLinksAsync"/>).
/// </summary>
internal interface ITranslationAggregateLinkFactory
{
    /// <param name="id">Used in every href.</param>
    /// <param name="status">A row with nothing to translate gets only <c>self</c> and <c>history</c> (#1421, #50).</param>
    /// <param name="isRemoved">A removed row gets only <c>self</c> and <c>history</c>.</param>
    ValueTask<List<LinkDto>> CreateTranslationLinksAsync(
        TranslationId id,
        TranslationStatus status,
        bool isRemoved);

    /// <summary>
    /// The links of one proposal of a row, none of them on a removed row (spec 0014): <c>approve</c> on the
    /// waiting one, on an approved one that is not live (a restore, #50), and on the live one of a row in "Do
    /// ponownego sprawdzenia" (approve again); <c>reject</c> on the waiting one, never for its author. A wrong
    /// marker count does not take <c>approve</c> away, so that bulk approve can skip and count such a row (#1524).
    /// The request names the proposal in its body, so the href is the row's.
    /// </summary>
    ValueTask<List<LinkDto>> CreateProposalLinksAsync(
        TranslationId translationId,
        TranslationProposalOutcome outcome,
        TranslatorId authorId,
        bool isLive,
        TranslationStatus status,
        bool isRemoved,
        TranslationLinkCaller caller);

    /// <summary>
    /// The links of one list item and of its proposal, for the translation list and for a text of a catalog
    /// entry. Neither ever shows a removed row.
    /// </summary>
    ValueTask AttachListItemLinksAsync(TranslationListItemResponse item, TranslationLinkCaller caller);

    /// <summary>
    /// The panel of identical rows: <c>fill-identical</c> only while at least one other row with no approved
    /// translation has the same source (#1587, #1648, ADR-0040 amendment). The caller has already been checked
    /// for the panel's role.
    /// </summary>
    ValueTask<List<LinkDto>> CreateSameSourceTextLinksAsync(TranslationId id, int fillableIdenticalCount);

    /// <summary>
    /// The writes of many rows: <c>bulk-approve</c> (#322) and <c>bulk-reject</c> (#1345), both the admin's.
    /// </summary>
    ValueTask<List<LinkDto>> CreateCollectionLinksAsync(TranslationLinkCaller caller);
}
