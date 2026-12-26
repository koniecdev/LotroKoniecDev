using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

/// <summary>
/// A glossary entry whose term is in the English of a row (spec 0024). The editor shows it, and warns when
/// the Polish has none of its forms, unless <see cref="WarnsWhenMissing"/> is off.
/// </summary>
public sealed record GlossaryTermResponse(
    GlossaryEntryId EntryId,
    string EnglishTerm,
    string PolishTerm,
    string? Note,
    IReadOnlyList<string> OtherPolishForms,
    bool WarnsWhenMissing);
