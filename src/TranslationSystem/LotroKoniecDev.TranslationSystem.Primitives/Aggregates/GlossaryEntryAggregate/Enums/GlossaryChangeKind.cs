namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;

/// <summary>
/// What one row of the glossary's history did (spec 0024). A value added later would break the previous app
/// revision, because EF and the website's JSON reader fail on a name they do not know.
/// </summary>
public enum GlossaryChangeKind
{
    Unset,
    Created,
    Changed,
    Removed
}
