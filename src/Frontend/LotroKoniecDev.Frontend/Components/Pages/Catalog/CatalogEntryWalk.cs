using LotroKoniecDev.Frontend.Infrastructure.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// Where a translator can go from one text of an entry, in the order of the entry's page (#371). It stops only at
/// the texts the caller may save.
/// </summary>
/// <param name="NextUntranslated">
/// The first one after this text, else the first one from the start, so a text skipped earlier is found again.
/// </param>
public sealed record CatalogEntryWalk(
    TranslationId? Previous,
    TranslationId? Next,
    TranslationId? NextUntranslated)
{
    /// <summary>
    /// Null when the entry has no such text any more, which only an import can do. A text the entry uses twice counts
    /// once, at its first place: from the second one a walk would come back to the first and never end.
    /// </summary>
    public static CatalogEntryWalk? From(CatalogEntryDetailResponse entry, int fileId, long gossipId)
    {
        ArgumentNullException.ThrowIfNull(entry);

        List<CatalogTextSlotResponse> texts =
        [
            .. CatalogEntrySections.From(entry.Slots).AllInOrder.DistinctBy(slot => (slot.FileId, slot.GossipId))
        ];

        // By the slot's own numbers: a text that Companion names keeps its slot when an import removes it from the game,
        // but it has no translation.
        int current = texts.FindIndex(slot => slot.FileId == fileId && slot.GossipId == gossipId);
        if (current < 0)
        {
            return null;
        }

        List<TranslationListItemResponse> before = StopsAmong(texts[..current]);
        List<TranslationListItemResponse> after = StopsAmong(texts[(current + 1)..]);

        return new CatalogEntryWalk(
            before.LastOrDefault()?.Id,
            after.FirstOrDefault()?.Id,
            after.Concat(before).FirstOrDefault(row => row.Status is TranslationStatus.Untranslated)?.Id);
    }

    private static List<TranslationListItemResponse> StopsAmong(List<CatalogTextSlotResponse> texts) =>
    [
        .. texts
            .Select(slot => slot.Translation)
            .OfType<TranslationListItemResponse>()
            .Where(row => row.Links.HasLink(Rels.Upsert))
    ];
}
