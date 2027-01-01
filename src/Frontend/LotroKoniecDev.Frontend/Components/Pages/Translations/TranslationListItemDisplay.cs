using LotroKoniecDev.Frontend.Infrastructure.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>
/// What a page shows of a row and offers for it, for every page that draws the item of the translation list
/// (spec 0014).
/// </summary>
internal static class TranslationListItemDisplay
{
    /// <summary>
    /// The text a bulk approve would send, else the row's own text (spec 0014): a newer text that waits shows
    /// instead of the live one. The author comes from the same object as the text, so a page never names the person
    /// who wrote another text (#1544).
    /// </summary>
    public static (string? Text, TranslatorSummaryResponse? Author) Shown(TranslationListItemResponse item) =>
        item.ProposalToApprove is { } proposal
            ? (proposal.Text, proposal.Author)
            : (item.TranslatedText, item.Submitter);

    public static string? ShownText(TranslationListItemResponse item) => Shown(item).Text;

    /// <summary>The server decides: only a proposal the caller may approve carries <c>approve</c> (ADR-0040).</summary>
    public static bool IsApprovable(TranslationListItemResponse item) =>
        item.ProposalToApprove?.Links.HasLink(Rels.Approve) == true;

    /// <summary>As <see cref="IsApprovable"/>: never the caller's own text, and never one that is already decided.</summary>
    public static bool IsRejectable(TranslationListItemResponse item) =>
        item.ProposalToApprove?.Links.HasLink(Rels.Reject) == true;

    public static bool HasChangeWaiting(TranslationListItemResponse item) =>
        item.Status is TranslationStatus.Approved && item.ProposalToApprove is not null;
}
