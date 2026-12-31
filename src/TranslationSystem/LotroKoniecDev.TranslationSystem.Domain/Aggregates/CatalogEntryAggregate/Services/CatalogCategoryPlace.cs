using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

/// <summary>
/// Where one category stands on the start page of the catalog. See <see cref="CatalogCategoryPlaces"/>.
/// </summary>
/// <param name="Zone">The shown name of the zone. Only in <see cref="CatalogCategoryGroup.Zones"/>.</param>
/// <param name="Part">
/// The name inside the zone, such as "The Great Delving", or the whole name when it has no colon. Only in
/// <see cref="CatalogCategoryGroup.Zones"/>.
/// </param>
/// <param name="IsKnown">False when no rule fits the name, so it stands with the rest until it gets a line.</param>
public sealed record CatalogCategoryPlace(CatalogCategoryGroup Group, string? Zone, string? Part, bool IsKnown);
