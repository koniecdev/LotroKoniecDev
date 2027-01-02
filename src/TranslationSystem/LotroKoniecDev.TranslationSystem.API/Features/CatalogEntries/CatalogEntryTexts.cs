using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The texts that LOTRO Companion does not name for an entry. For a quest or a deed these are the other texts of its
/// own file (#1895): the game keeps all texts of one quest in one file, the file of its <c>Name</c> text. Every read
/// that shows or counts the texts of an entry adds them to the stored slots. For an item it is its name (#374).
/// </summary>
internal static class CatalogEntryTexts
{
    /// <summary>
    /// The role of such a text in an answer. The catalog never stores it.
    /// </summary>
    public const string OtherRole = "Other";

    /// <summary>
    /// The role of a name that the import found by its key (#374). Companion does not name that text, so without a live
    /// row it is no missing text: every read of stored slots leaves such a slot out.
    /// </summary>
    public static string FoundNameRole => CompanionTextRoles.FoundName.Value;

    /// <summary>
    /// One row per entry and live text. An entry of another kind has none, and neither has one with no
    /// <c>Name</c> text.
    /// </summary>
    public static IQueryable<CatalogEntryOtherTextRow> OthersIn(IApplicationReadDbContext readDbContext)
    {
        string nameRole = CompanionTextRoles.Name.Value;

        // "Not named" compares both numbers: a deed can name a text of another file whose GossipId is also in its
        // own file.
        return readDbContext.CatalogEntries
            .Where(entry => entry.Kind == nameof(CatalogKind.Quest) || entry.Kind == nameof(CatalogKind.Deed))
            .Join(
                readDbContext.CatalogTextSlots.Where(slot => slot.Role == nameRole),
                entry => entry.Id,
                slot => slot.EntryId,
                (entry, slot) => new { Entry = entry, slot.FileId })
            .Join(
                readDbContext.Translations.Where(translation => translation.RemovedInVersion == null),
                own => own.FileId,
                translation => translation.FileId,
                (own, translation) => new { own.Entry, Translation = translation })
            .Where(text => !readDbContext.CatalogTextSlots.Any(slot =>
                slot.EntryId == text.Entry.Id
                && slot.FileId == text.Translation.FileId
                && slot.GossipId == text.Translation.GossipId))
            .Select(text => new CatalogEntryOtherTextRow { Entry = text.Entry, Translation = text.Translation });
    }
}
