namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

/// <summary>
/// A new agreed term. The load file of the first terms holds a list of these (spec 0024).
/// </summary>
public sealed record CreateGlossaryEntryRequest(
    string EnglishTerm,
    string PolishTerm,
    string? Note = null,
    IReadOnlyList<string>? OtherPolishForms = null,
    bool WarnsWhenMissing = true);
