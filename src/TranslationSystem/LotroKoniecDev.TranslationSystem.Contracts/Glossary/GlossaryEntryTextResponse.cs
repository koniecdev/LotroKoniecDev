namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

public sealed record GlossaryEntryTextResponse(
    string EnglishTerm,
    string PolishTerm,
    string? Note,
    IReadOnlyList<string> OtherPolishForms,
    bool WarnsWhenMissing);
