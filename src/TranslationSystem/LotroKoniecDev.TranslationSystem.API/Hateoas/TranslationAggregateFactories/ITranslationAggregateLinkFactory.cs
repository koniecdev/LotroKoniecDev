using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;

/// <summary>
/// Never offers an action that would lead nowhere. Every link here, <c>self</c> included, needs the
/// translator role, so any other caller gets none (#309).
/// </summary>
internal interface ITranslationAggregateLinkFactory
{
    /// <param name="id">Used in the <c>self</c>, <c>upsert</c> and <c>same-source-text</c> hrefs.</param>
    /// <param name="status">A row with nothing to translate gets only <c>self</c> (#1421).</param>
    /// <param name="isRemoved">A removed row gets only <c>self</c>.</param>
    /// <param name="callerIsTranslator">A translator or an admin. Anonymous readers get no links.</param>
    ValueTask<List<LinkDto>> CreateTranslationLinksAsync(
        TranslationId id,
        TranslationStatus status,
        bool isRemoved,
        bool callerIsTranslator);

    /// <summary>
    /// The links of a row's waiting or live proposal: <c>approve</c> on the waiting one, and on the live
    /// one of a row in "Do ponownego sprawdzenia" (approve again), never on a removed row (spec 0014). The
    /// request names the proposal in its body, so the href is the row's.
    /// </summary>
    /// <param name="outcome">Waiting for the waiting proposal, Approved for the live one.</param>
    ValueTask<List<LinkDto>> CreateProposalLinksAsync(
        TranslationId translationId,
        TranslationProposalOutcome outcome,
        TranslationStatus status,
        bool isRemoved,
        bool callerIsAdmin);

    /// <summary>
    /// The links of one list item and of its proposal, for the translation list and for a text of a catalog
    /// entry. Neither ever shows a removed row.
    /// </summary>
    ValueTask AttachListItemLinksAsync(TranslationListItemResponse item, bool callerIsTranslator, bool callerIsAdmin);

    /// <summary>
    /// The panel of identical rows: <c>fill-identical</c> only while at least one empty row has the same
    /// source (#1587, ADR-0040 amendment). The caller has already been checked for the panel's role.
    /// </summary>
    ValueTask<List<LinkDto>> CreateSameSourceTextLinksAsync(TranslationId id, int emptyIdenticalCount);

    /// <summary>
    /// Today only the admin action <c>bulk-approve</c> (#322).
    /// </summary>
    ValueTask<List<LinkDto>> CreateCollectionLinksAsync(bool callerIsAdmin);
}
