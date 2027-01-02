using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Every kind of file the import can read (spec 0008). A file with the shape of <c>items.xml</c> needs only a row here
/// and a <see cref="CatalogKind"/>.
/// </summary>
internal static class CompanionRecordMaps
{
    /// <summary>
    /// The game keeps the name of a thing under this number, in the file with the other texts of that thing.
    /// </summary>
    private const long GameNameGossipId = 228_870_261;

    public static readonly IReadOnlyList<ICompanionRecordMap> All =
    [
        new QuestRecordMap(),
        new DeedRecordMap(),
        new HarvestedRecordMap(
            FileName: "items.xml",
            RecordName: "item",
            Kind: CatalogKind.Item,
            IdAttribute: "key",
            NameAttribute: "name",
            CategoryAttribute: "class",
            CategoryListName: "ItemClass",
            NoCategoryNumber: "0",
            NameGossipId: GameNameGossipId)
    ];
}
