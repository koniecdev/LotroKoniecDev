namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;

/// <summary>
/// The database keeps the name of a kind as text, so a rename follows ADR-0023, like a column. Page and API
/// reads keep that text and never parse it, or a kind from an address, into this enum: after a rollback it
/// can be a kind this release does not know. Compare text with <c>nameof(CatalogKind.Quest)</c> there
/// (ADR-0086 §7).
/// </summary>
public enum CatalogKind
{
    Unset,
    Quest,
    Deed,
    Item
}
