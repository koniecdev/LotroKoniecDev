using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// A zone, a part of a zone, or a name of another group. The quests and the deeds of one name stand together.
/// </summary>
/// <param name="LevelRange">Only on a zone, and null for a zone with no level.</param>
/// <param name="LowestLevel">Without the few entries far from the rest. Null when no entry has a fixed level.</param>
/// <param name="Kinds">The quests first. Only the kinds that have entries here.</param>
/// <param name="Parts">Every name inside a zone. Empty when the zone has only its own.</param>
public sealed record CatalogCategoryRowResponse(
    string Name,
    CatalogLevelRange? LevelRange,
    int? LowestLevel,
    int? HighestLevel,
    IReadOnlyList<CatalogCategoryNumbersResponse> Kinds,
    IReadOnlyList<CatalogCategoryRowResponse> Parts);
