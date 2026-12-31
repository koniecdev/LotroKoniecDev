namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The Polish names of the catalog's kinds. A kind is plain text for a client, and one that is not here shows as
/// it is (ADR-0086 §7).
/// </summary>
internal static class CatalogKindDisplay
{
    /// <summary>The kind the API lists when the address names none.</summary>
    public const string Default = "Quest";

    private const string Deed = "Deed";

    /// <summary>In the order they are shown.</summary>
    public static IReadOnlyList<string> Kinds { get; } = [Default, Deed];

    /// <summary>Our spelling of a kind we know, because the API matches a kind in any letter case. Else null.</summary>
    public static string? FindKnown(string kind) =>
        Kinds.FirstOrDefault(known => string.Equals(known, kind, StringComparison.OrdinalIgnoreCase));

    public static string Label(string kind) => FindKnown(kind) switch
    {
        Default => "Zadania",
        Deed => "Czyny",
        _ => kind
    };

    /// <summary>The link to the whole list of the kind.</summary>
    public static string WholeListLabel(string kind) => $"Wszystkie {Label(kind).ToLowerInvariant()}";

    /// <summary>The name of one entry of the kind.</summary>
    public static string SingularLabel(string kind) => FindKnown(kind) switch
    {
        Default => "Zadanie",
        Deed => "Czyn",
        _ => kind
    };

    /// <summary>For a sentence or a button that leads back to one entry: „Wróć do zadania”.</summary>
    public static string Genitive(string kind) => FindKnown(kind) switch
    {
        Default => "zadania",
        Deed => "czynu",
        _ => "wpisu"
    };

    public static string EntryTitle(string kind, string name) => $"{SingularLabel(kind)}: {name}";
}
