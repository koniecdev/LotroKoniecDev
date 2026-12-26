namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

/// <summary>
/// The whole text of the entry after the change. <see cref="LatestChangeId"/> is the one the form was opened
/// with, so a change somebody made in the meantime is refused, not overwritten.
/// </summary>
public sealed record UpdateGlossaryEntryRequest(
    string EnglishTerm,
    string PolishTerm,
    string? Note,
    IReadOnlyList<string>? OtherPolishForms,
    bool WarnsWhenMissing,
    Guid LatestChangeId);
