using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;

/// <summary>
/// A removed entry stays in the table, so a query that shows entries leaves out <see cref="IsRemoved"/> by
/// itself (ADR-0090). <see cref="OtherPolishForms"/> holds one form per line.
/// </summary>
public sealed record GlossaryEntryReadModel(
    GlossaryEntryId Id,
    string EnglishTerm,
    string PolishTerm,
    string? Note,
    string OtherPolishForms,
    bool WarnsWhenMissing,
    string MatchText,
    bool IsRemoved,
    GlossaryChangeId LatestChangeId);
