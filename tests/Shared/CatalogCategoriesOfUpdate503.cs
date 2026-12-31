using System.Globalization;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Every category of the quests and deeds of Update 50.3, with the place that ticket #1974 gives it and the levels
/// of its entries. The places were typed by hand in the ticket, so never write the file again from the code that
/// finds them.
/// </summary>
internal static class CatalogCategoriesOfUpdate503
{
    public const string Quest = "Quest";
    public const string Deed = "Deed";

    private const string NoLevel = "-";

    public static IReadOnlyList<Row> Rows { get; } =
    [
        .. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "TestData", "catalog-categories-update-50.3.tsv"))
            .Where(line => !line.StartsWith('#'))
            .Select(line => Read(line.Split('\t')))
    ];

    private static Row Read(string[] columns) =>
        new(columns[0], columns[1], columns[2], BlankAsNull(columns[3]), BlankAsNull(columns[4]),
            [.. columns[5].Split(' ').Select(ReadLevel)]);

    private static (int? Level, int Entries) ReadLevel(string text)
    {
        string[] parts = text.Split(':');

        return (parts[0] == NoLevel ? null : NumberOf(parts[0]), NumberOf(parts[1]));
    }

    private static string? BlankAsNull(string text) => text.Length is 0 ? null : text;

    private static int NumberOf(string text) => int.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    /// <param name="Zone">The zone's shown name. Only for a zone.</param>
    /// <param name="Range">The level range of the whole zone. Only for a zone.</param>
    internal sealed record Row(
        string Kind,
        string Category,
        string Group,
        string? Zone,
        string? Range,
        IReadOnlyList<(int? Level, int Entries)> Levels);
}
