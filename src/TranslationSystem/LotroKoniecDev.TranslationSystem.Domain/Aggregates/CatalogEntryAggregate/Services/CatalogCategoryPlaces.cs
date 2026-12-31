using System.Globalization;
using System.Text;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

/// <summary>
/// Finds the zone or the group of every category name (spec 0008). A place depends on the other names, so it is
/// worked out on every read and never stored: an import can replace the quests alone, and the places of the deeds
/// change with them (ADR-0086).
/// </summary>
public static class CatalogCategoryPlaces
{
    private const string PartSeparator = ": ";
    private const string Article = "the ";

    /// <summary>U+FFFE, which Unicode gives to no character.</summary>
    private const int NoCharacter = 0xFFFE;

    private static readonly IReadOnlyDictionary<string, KnownPlace> Lines = ReadLines();

    private static readonly IReadOnlyList<(string Beginning, KnownPlace Place)> Beginnings =
    [
        .. CatalogCategoryLines.Beginnings.Select(line => (Fold(line.Beginning), new KnownPlace(line.Group, ZoneKey: null)))
    ];

    private static readonly IReadOnlyDictionary<string, string> LineNamesOfZones = CatalogCategoryLines.Zones
        .Concat(CatalogCategoryLines.ZonesOfOtherNames.Values)
        .Distinct()
        .ToDictionary(Fold);

    /// <summary>
    /// The first rule that fits decides:
    /// <list type="number">
    /// <item>a line by hand;</item>
    /// <item>a known beginning of a group that is no zone. The text before a colon is one too, when that text alone
    /// already stands in such a group;</item>
    /// <item>a name with a colon is a part of the zone before it, also when nobody knows that zone;</item>
    /// <item>the name of a zone, or of a part that only one zone has;</item>
    /// <item>everything else is <see cref="CatalogCategoryGroup.Other"/> and not known.</item>
    /// </list>
    /// </summary>
    /// <param name="names">The names of the quests and of the deeds together.</param>
    public static IReadOnlyDictionary<string, CatalogCategoryPlace> Of(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        Dictionary<string, (KnownPlace Place, string Part)> placed = [];
        Dictionary<string, HashSet<string>> zonesOfParts = [];
        Dictionary<string, string> namesOfZones = new(LineNamesOfZones);
        HashSet<string> zonesNamedByTheGame = [];

        // In this order, so the first of two spellings of one zone is always the same one.
        foreach (string name in names.Distinct().Order(StringComparer.Ordinal))
        {
            if (FindKnown(name) is { } known)
            {
                placed[name] = (known, name);
                continue;
            }

            if (name.Split(PartSeparator, count: 2, StringSplitOptions.TrimEntries) is not [{ Length: > 0 } beforeColon, { Length: > 0 } part])
            {
                continue;
            }

            KnownPlace? placeOfZone = FindKnown(beforeColon);
            if (placeOfZone is { ZoneKey: null })
            {
                placed[name] = (placeOfZone, name);
                continue;
            }

            string zoneKey = placeOfZone?.ZoneKey ?? Fold(beforeColon);
            placed[name] = (new KnownPlace(CatalogCategoryGroup.Zones, zoneKey), part);

            if (!zonesOfParts.TryGetValue(Fold(part), out HashSet<string>? zones))
            {
                zones = [];
                zonesOfParts.Add(Fold(part), zones);
            }

            zones.Add(zoneKey);

            // The game's own spelling goes before the one of our line, so a name it changes changes here too.
            if (Fold(beforeColon) == zoneKey && zonesNamedByTheGame.Add(zoneKey))
            {
                namesOfZones[zoneKey] = beforeColon;
            }
        }

        return names.Distinct().ToDictionary(name => name, PlaceOf);

        CatalogCategoryPlace PlaceOf(string name)
        {
            if (placed.TryGetValue(name, out (KnownPlace Place, string Part) found))
            {
                return found.Place.ZoneKey is { } placedZone
                    ? InZone(placedZone, found.Part)
                    : new CatalogCategoryPlace(found.Place.Group, Zone: null, Part: null, IsKnown: true);
            }

            string key = Fold(name);
            if (namesOfZones.ContainsKey(key))
            {
                return InZone(key, name);
            }

            return zonesOfParts.TryGetValue(key, out HashSet<string>? zones) && zones.Count is 1
                ? InZone(zones.Single(), name)
                : new CatalogCategoryPlace(CatalogCategoryGroup.Other, Zone: null, Part: null, IsKnown: false);
        }

        CatalogCategoryPlace InZone(string zoneKey, string part) =>
            new(CatalogCategoryGroup.Zones, namesOfZones[zoneKey], part, IsKnown: true);
    }

    /// <summary>
    /// The form that names are compared in: no accents, lower case and no "The" at the start. The game changed
    /// "Tirith Rhaw" to "Tírith Rhaw", and its deeds say "Cape of Umbar" where the quests say "The Cape of Umbar".
    /// </summary>
    public static string Fold(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        // Normalize throws on U+FFFE and on half of a surrogate pair. The runes already replace the second one.
        string normalizable = string.Concat(name
            .EnumerateRunes()
            .Select(character => character.Value is NoCharacter ? " " : character.ToString()));
        string withoutAccents = string.Concat(normalizable
            .Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) is not UnicodeCategory.NonSpacingMark));
        string lowerCase = withoutAccents.ToLowerInvariant();

        return lowerCase.StartsWith(Article, StringComparison.Ordinal) ? lowerCase[Article.Length..] : lowerCase;
    }

    /// <summary>
    /// A category that the game's list gives no name keeps its number, and the same number means another category for
    /// quests than for deeds (spec 0008).
    /// </summary>
    public static bool IsNumber(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return name.Length > 0 && name.All(char.IsAsciiDigit);
    }

    private static KnownPlace? FindKnown(string name)
    {
        string key = Fold(name);

        return Lines.TryGetValue(key, out KnownPlace? line)
            ? line
            : Beginnings
                .Where(known => key.StartsWith(known.Beginning, StringComparison.Ordinal))
                .Select(known => known.Place)
                .FirstOrDefault();
    }

    private static Dictionary<string, KnownPlace> ReadLines()
    {
        IEnumerable<(string Name, KnownPlace Place)> zones = CatalogCategoryLines.Zones
            .Select(name => (name, new KnownPlace(CatalogCategoryGroup.Zones, Fold(name))));
        IEnumerable<(string Name, KnownPlace Place)> otherNamesOfZones = CatalogCategoryLines.ZonesOfOtherNames
            .Select(line => (line.Key, new KnownPlace(CatalogCategoryGroup.Zones, Fold(line.Value))));
        IEnumerable<(string Name, KnownPlace Place)> otherGroups = CatalogCategoryLines.NamesOfOtherGroups
            .SelectMany(group => group.Value.Select(name => (name, new KnownPlace(group.Key, ZoneKey: null))));

        // Throws on a name with two lines, so a mistake in the lines fails the first test.
        return zones.Concat(otherNamesOfZones).Concat(otherGroups).ToDictionary(line => Fold(line.Name), line => line.Place);
    }

    /// <param name="ZoneKey">The folded name of the zone, or null for a group that is no zone.</param>
    private sealed record KnownPlace(CatalogCategoryGroup Group, string? ZoneKey);
}
