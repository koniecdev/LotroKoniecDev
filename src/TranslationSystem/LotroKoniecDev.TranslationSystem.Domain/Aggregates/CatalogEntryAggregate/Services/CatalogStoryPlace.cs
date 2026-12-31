using System.Globalization;
using System.Text.RegularExpressions;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

/// <summary>
/// The place of a category in the story of the game: "Epic - Vol. I, Book 9" stands before "Book 10", although the
/// alphabet says otherwise (spec 0008). Every other story comes after the volumes.
/// </summary>
/// <param name="Book">0 for the prologue. An interlude comes after the books.</param>
public sealed partial record CatalogStoryPlace(int Volume, int Book) : IComparable<CatalogStoryPlace>
{
    private const string VolumeGroup = "volume";
    private const string PrologueGroup = "prologue";
    private const string BookGroup = "book";

    private static readonly string[] RomanNumerals = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X"];

    private static readonly CatalogStoryPlace AfterTheVolumes = new(int.MaxValue, int.MaxValue);

    public int CompareTo(CatalogStoryPlace? other) =>
        other is null ? 1 : (Volume, Book).CompareTo((other.Volume, other.Book));

    public static CatalogStoryPlace Of(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        Match match = EpicName().Match(name);
        int volume = Array.IndexOf(RomanNumerals, match.Groups[VolumeGroup].Value);
        if (!match.Success || volume < 0)
        {
            return AfterTheVolumes;
        }

        int book = match.Groups[PrologueGroup].Success ? 0
            : match.Groups[BookGroup].Success ? int.Parse(match.Groups[BookGroup].Value, CultureInfo.InvariantCulture)
            : int.MaxValue;

        return new CatalogStoryPlace(volume, book);
    }

    [GeneratedRegex(
        @"^Epic - Vol\. (?<volume>[A-Z]+), (?:(?<prologue>Prologue)|Book (?<book>[0-9]{1,4})\b)?",
        RegexOptions.CultureInvariant)]
    private static partial Regex EpicName();
}
