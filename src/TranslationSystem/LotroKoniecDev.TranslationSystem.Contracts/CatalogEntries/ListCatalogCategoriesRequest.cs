namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// The option of the category list (#1478). No client sends <see cref="Kind"/> yet, so the record has no method
/// that builds the address. Without a kind the API takes the quests.
/// </summary>
public sealed record ListCatalogCategoriesRequest(string? Kind = null);
