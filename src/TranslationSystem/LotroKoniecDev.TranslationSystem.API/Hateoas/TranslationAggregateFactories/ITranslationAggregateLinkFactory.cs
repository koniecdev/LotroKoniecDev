using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;

/// <summary>
/// Never offers an action that would lead nowhere. Every link here, <c>self</c> included, needs the
/// translator role, so any other caller gets none (#309). A row the previous app revision wrote takes no
/// action until #1388 reconciles it (spec 0014, "The deploy window").
/// </summary>
internal interface ITranslationAggregateLinkFactory
{
    /// <param name="id">Used in the <c>self</c> and <c>same-source-text</c> hrefs.</param>
    /// <param name="isRemoved">A removed row gets only <c>self</c>.</param>
    /// <param name="isOutOfStep">A row out of step gets no <c>upsert</c>.</param>
    /// <param name="callerIsTranslator">A translator or an admin. Anonymous readers get no links.</param>
    ValueTask<List<LinkDto>> CreateTranslationLinksAsync(
        TranslationId id,
        bool isRemoved,
        bool isOutOfStep,
        bool callerIsTranslator);

    /// <summary>
    /// The links of a row's waiting or live proposal: <c>approve</c> on the waiting one, and on the live
    /// one of a row in "Do ponownego sprawdzenia" (approve again), never on a removed row or a row out of
    /// step (spec 0014). The request names the proposal in its body, so the href is the row's.
    /// </summary>
    /// <param name="outcome">Waiting for the waiting proposal, Approved for the live one.</param>
    ValueTask<List<LinkDto>> CreateProposalLinksAsync(
        TranslationId translationId,
        TranslationProposalOutcome outcome,
        TranslationStatus status,
        bool isRemoved,
        bool isOutOfStep,
        bool callerIsAdmin);

    /// <summary>
    /// The panel of identical rows: <c>fill-identical</c> only while at least one empty row has the same
    /// source (#1587, ADR-0040 amendment) and the asked row is not out of step. The caller has already been
    /// checked for the panel's role.
    /// </summary>
    ValueTask<List<LinkDto>> CreateSameSourceTextLinksAsync(TranslationId id, int emptyIdenticalCount, bool askedIsOutOfStep);

    /// <summary>
    /// Today only the admin action <c>bulk-approve</c> (#322).
    /// </summary>
    ValueTask<List<LinkDto>> CreateCollectionLinksAsync(bool callerIsAdmin);
}
