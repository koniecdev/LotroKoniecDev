namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// The keys of <see cref="ListCatalogEntriesRequest.Sort"/>. The API answers an unknown key with the default
/// order and no error, so a client that types a key by hand would never notice a mistake.
/// </summary>
public static class CatalogEntrySortKeys
{
    public const string Category = "category";
    public const string Level = "level";
    public const string Name = "name";
    public const string Progress = "progress";
}
