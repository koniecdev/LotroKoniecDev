using System.Globalization;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The Polish names of the roles a text can have (spec 0008). A role with a capital letter is our word, any other is
/// the name of an attribute in the LOTRO Companion file. A role is plain text for a client, and one that is not here
/// shows as it is.
/// </summary>
internal static class CatalogTextRoleDisplay
{
    /// <summary>A text of the entry's own file that LOTRO Companion does not name (#1895).</summary>
    public const string Other = "Other";

    public static string Label(string role) => role switch
    {
        "Name" => "Nazwa",
        "Description" => "Opis",
        "Bestowal" => "Przyjęcie zadania",
        "Objective" => "Cel",
        "ObjectiveDialog" => "Dialog",
        "ObjectiveProgress" => "Komunikat o postępie",
        "Billboard" => "Krótki napis",
        "EndDialog" => "Kwestia przy wyjściu z instancji",
        "CompletionComment" => "Komentarz po ukończeniu zadania",
        "LoreInfo" => "Tekst fabularny",
        // The name of an item, which the import found by its key (#374).
        "FoundName" => "Nazwa",
        "description" => "Opis",
        "pluralName" => "Liczba mnoga",
        "descriptionOverride" => "Opis statystyki",
        "label" => "Opis efektu",
        Other => "Inny tekst",
        _ => role
    };

    /// <summary>A text can belong to no step, also a progress text (#364).</summary>
    public static string PlaceLabel(string role, int? step) =>
        step is { } number
            ? string.Create(CultureInfo.InvariantCulture, $"Krok {number}: {Label(role)}")
            : Label(role);
}
