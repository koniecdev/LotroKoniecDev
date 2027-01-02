using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Finds the name text of each record by its key (spec 0008, #374). LOTRO Companion gives the name of an item only as
/// plain words, but the game keeps it in the file of the item's description, always under the same GossipId. Names are
/// compared only with each other, never with a text of the game.
/// </summary>
internal static class CompanionFoundNames
{
    private const string DescriptionRole = "description";

    /// <summary>
    /// The name stands in front of the other texts. A file whose records have different names gives none of them one,
    /// because nobody can tell whose name it holds.
    /// </summary>
    public static IReadOnlyList<CompanionRecord> AddTo(IReadOnlyList<CompanionRecord> records, long nameGossipId)
    {
        ArgumentNullException.ThrowIfNull(records);

        HashSet<int> filesWithOneName =
        [
            .. records
                .GroupBy(OwnFileOf, record => record.Name)
                .Where(names => names.Distinct().Count() is 1)
                .Select(names => names.Key)
        ];

        return [.. records.Select(record => WithName(record, filesWithOneName, nameGossipId))];
    }

    private static CompanionRecord WithName(
        CompanionRecord record,
        HashSet<int> filesWithOneName,
        long nameGossipId)
    {
        int fileId = OwnFileOf(record);
        FragmentKey nameKey = FragmentKey.Create(fileId, nameGossipId).Value;

        // A record that names the text itself would show it and count it twice.
        if (!filesWithOneName.Contains(fileId) || record.Texts.Any(text => text.FragmentKey == nameKey))
        {
            return record;
        }

        CatalogText name = new(CompanionTextRoles.FoundName, ObjectiveIndex: null, nameKey);

        return record with { Texts = [name, .. record.Texts] };
    }

    /// <summary>
    /// The file of the description. An item with none takes the file of its first text: no item of the game has texts
    /// in two files.
    /// </summary>
    private static int OwnFileOf(CompanionRecord record) =>
        (record.Texts.FirstOrDefault(text => text.Role.Value is DescriptionRole) ?? record.Texts[0]).FragmentKey.FileId;
}
