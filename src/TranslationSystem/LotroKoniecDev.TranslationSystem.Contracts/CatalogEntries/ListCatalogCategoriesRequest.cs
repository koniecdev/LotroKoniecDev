using LotroKoniecDev.TranslationSystem.Contracts.Common;

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// The option of the category list (#1478). Without a <see cref="Kind"/> the API takes the quests.
/// </summary>
public sealed record ListCatalogCategoriesRequest(string? Kind = null)
{
    /// <summary>A blank kind is left out.</summary>
    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters() =>
        string.IsNullOrWhiteSpace(Kind) ? [] : [QueryParameter.Of(nameof(Kind), Kind)];
}
