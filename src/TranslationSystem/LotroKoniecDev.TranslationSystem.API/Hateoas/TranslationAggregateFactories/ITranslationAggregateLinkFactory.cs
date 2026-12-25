using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;

/// <summary>
/// Never offers an action that would lead nowhere, except an <c>approve</c> of a text with a wrong marker
/// count (see <see cref="CreateProposalLinksAsync"/>). Every link here, <c>self</c> included, needs the
/// translator role, so any other caller gets none (#309).
/// </summary>
internal interface ITranslationAggregateLinkFactory
{
    /// <param name="id">Used in every href.</param>
    /// <param name="status">A row with nothing to translate gets only <c>self</c> and <c>history</c> (#1421, #50).</param>
    /// <param name="isRemoved">A removed row gets only <c>self</c> and <c>history</c>.</param>
    /// <param name="callerIsTranslator">A translator or an admin. Anonymous readers get no links.</param>
    ValueTask<List<LinkDto>> CreateTranslationLinksAsync(
        TranslationId id,
        TranslationStatus status,
        bool isRemoved,
        bool callerIsTranslator);

    /// <summary>
    /// The links of one proposal of a row: <c>approve</c> on the waiting one, on an approved one that is not
    /// live (a restore, #50), and on the live one of a row in "Do ponownego sprawdzenia" (approve again),
    /// never on a removed row (spec 0014). A wrong marker count does not take it away, so that bulk approve can
    /// skip and count such a row (#1524). The request names the proposal in its body, so the href is the row's.
    /// </summary>
    ValueTask<List<LinkDto>> CreateProposalLinksAsync(
        TranslationId translationId,
        TranslationProposalOutcome outcome,
        bool isLive,
        TranslationStatus status,
        bool isRemoved,
        bool callerIsAdmin);

    /// <summary>
    /// The links of one list item and of its proposal, for the translation list and for a text of a catalog
    /// entry. Neither ever shows a removed row.
    /// </summary>
    ValueTask AttachListItemLinksAsync(TranslationListItemResponse item, bool callerIsTranslator, bool callerIsAdmin);

    /// <summary>
    /// The panel of identical rows: <c>fill-identical</c> only while at least one other row with no approved
    /// translation has the same source (#1587, #1648, ADR-0040 amendment). The caller has already been checked
    /// for the panel's role.
    /// </summary>
    ValueTask<List<LinkDto>> CreateSameSourceTextLinksAsync(TranslationId id, int fillableIdenticalCount);

    /// <summary>
    /// Today only the admin action <c>bulk-approve</c> (#322).
    /// </summary>
    ValueTask<List<LinkDto>> CreateCollectionLinksAsync(bool callerIsAdmin);
}
