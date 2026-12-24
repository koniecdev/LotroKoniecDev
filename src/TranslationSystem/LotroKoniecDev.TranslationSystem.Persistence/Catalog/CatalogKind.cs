namespace LotroKoniecDev.TranslationSystem.Persistence.Catalog;

/// <summary>
/// The database keeps the name of a kind as text, so a rename follows ADR-0023, like a column. Never
/// parse a stored kind, or one from an address, into this enum: after a rollback it can be a kind this
/// release does not know. Compare it as text with <c>nameof(CatalogKind.Quest)</c> (ADR-0086 §7).
/// </summary>
public enum CatalogKind
{
    Unset,
    Quest,
    Deed
}
