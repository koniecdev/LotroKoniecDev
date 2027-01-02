using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// What an import changes on the start page of the catalog (spec 0008): the names that no rule places, so somebody
/// can add their lines, and the zones that are new. A kind that is not on that page says nothing here: a class of
/// items such as "Armour: Head" would read as the zone "Armour".
/// </summary>
internal static class CatalogCategoryNotices
{
    /// <param name="before">The categories of the catalog before the import.</param>
    public static IReadOnlyList<CatalogImportWarning> Of(
        IReadOnlyList<CompanionKindUpload> uploads,
        IReadOnlyCollection<CatalogCategoryCount> before)
    {
        ArgumentNullException.ThrowIfNull(uploads);
        ArgumentNullException.ThrowIfNull(before);

        UploadedNames[] uploaded =
        [
            .. uploads
                .Where(upload => CatalogCategoryCounts.Kinds.Contains(upload.Kind.ToString()))
                .Select(NamesOf)
        ];

        // A kind that is not in the zip keeps its entries, and its names help to place the uploaded ones.
        IEnumerable<string> kept = before
            .Where(count => uploads.All(upload => upload.Kind.ToString() != count.Kind))
            .Select(count => count.Category);

        IReadOnlyDictionary<string, CatalogCategoryPlace> places =
            CatalogCategoryPlaces.Of([.. uploaded.SelectMany(upload => upload.Names).Concat(kept).Distinct()]);

        HashSet<string> seenZones =
        [
            .. CatalogCategoryPlaces.Of([.. before.Select(count => count.Category).Distinct()]).Values
                .Select(place => place.Zone)
                .OfType<string>()
                .Select(CatalogCategoryPlaces.Fold)
        ];

        // In a catalog with no zone every one is new, and nobody needs that list.
        bool reportsNewZones = seenZones.Count > 0;
        List<CatalogImportWarning> notices = [];

        foreach ((string file, IReadOnlyList<string> names) in uploaded)
        {
            // A category that has only a number has a notice of its own.
            string[] withoutGroup = [.. names.Where(name => !places[name].IsKnown && !CatalogCategoryPlaces.IsNumber(name))];
            if (withoutGroup.Length > 0)
            {
                notices.Add(Describe(
                    CatalogImportWarningCodes.CategoryWithoutGroup,
                    file,
                    "These categories have no group, so they stand in the last one",
                    withoutGroup));
            }

            string[] newZones =
            [
                .. names
                    .Select(name => places[name].Zone)
                    .OfType<string>()
                    .Where(zone => seenZones.Add(CatalogCategoryPlaces.Fold(zone)))
            ];
            if (reportsNewZones && newZones.Length > 0)
            {
                notices.Add(Describe(CatalogImportWarningCodes.NewZone, file, "New zones in the catalog", newZones));
            }
        }

        return notices;
    }

    private static UploadedNames NamesOf(CompanionKindUpload upload) => new(
        CompanionRecordMaps.All.Single(recordMap => recordMap.Kind == upload.Kind).FileName,
        [
            .. upload.Entries
                .Select(entry => entry.Category?.Value)
                .OfType<string>()
                .Distinct()
                .Order(StringComparer.Ordinal)
        ]);

    private static CatalogImportWarning Describe(string code, string file, string message, string[] names) =>
        new(code, $"{file}: {message}: {string.Join(", ", names)}.", file, Count: null, FirstDid: null, names);

    private sealed record UploadedNames(string File, IReadOnlyList<string> Names);
}
