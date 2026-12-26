using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;

/// <summary>
/// The text before is null for a new entry, and the text after is null for a removed one.
/// </summary>
public sealed record GlossaryChangeReadModel(
    GlossaryChangeId Id,
    GlossaryEntryId EntryId,
    GlossaryChangeKind Kind,
    TranslatorId AuthorId,
    DateTimeOffset ChangedAt,
    string? BeforeEnglishTerm,
    string? BeforePolishTerm,
    string? BeforeNote,
    string? BeforeOtherPolishForms,
    bool? BeforeWarnsWhenMissing,
    string? AfterEnglishTerm,
    string? AfterPolishTerm,
    string? AfterNote,
    string? AfterOtherPolishForms,
    bool? AfterWarnsWhenMissing)
{
    /// <summary>Who made the change, joined so the display name can be shown (ADR-0004).</summary>
    public TranslatorReadModel? Author { get; init; }
}
